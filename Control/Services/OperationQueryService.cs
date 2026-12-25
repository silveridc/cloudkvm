using Control.Data.Context;
using Control.Model;
using Control.Security;

namespace Control.Services;

public sealed class OperationQueryService(OperationQueue operationQueue, ControlDatabase? database = null)
{
    public async Task<AdminServiceResult<OperationResponse>> CancelAsync(string node, string id, AdminActor? actor, CancellationToken cancellationToken)
    {
        if (actor?.Can("operation.read", node) != true)
        {
            return AdminServiceResult<OperationResponse>.Fail("Permission denied.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        }

        ControlOperation? operation = await operationQueue.GetCancellationCandidateAsync(node, id, cancellationToken);
        if (operation is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        string? permission = OperationAuditMetadata.Permission(operation.Type);
        if (permission is null || !actor.Can(permission, operation.Node)
            || (actor.Id != operation.Actor?.Id && !actor.IsSuperAdministrator))
        {
            return AdminServiceResult<OperationResponse>.Fail("Permission denied.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        }

        OperationEvidence evidence = new(database, actor, node);
        await evidence.AuthorizeAsync([operation], cancellationToken);
        if ((operation.Type != "images.upload" && !evidence.Visible(operation))
            || (operation.Type == "images.upload" && !actor.AllImageVersions))
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        // These workflows own durable intent, address or quota reservations. Their business APIs must reconcile them.
        if (operation.Type is "vm.provision" or "images.upload")
        {
            return CancelConflict("persistentIntent");
        }

        if (!OperationAuditMetadata.SupportsCancellation(operation.Type))
        {
            return CancelConflict("unsupportedType");
        }

        await operationQueue.NormalizeCancellationAsync(operation);
        if (operation.Status == OperationStatus.Cancelled)
        {
            return AdminServiceResult<OperationResponse>.Ok(ToResponse(operation, evidence));
        }

        if (operation.Status != OperationStatus.Queued)
        {
            return CancelConflict("notQueued");
        }

        OperationStateChange change = await operationQueue.CancelAsync(operation, actor, cancellationToken);
        if (change.Operation is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        // Do not return a replacement execution if the deterministic ID was reused after expiry.
        if (change.Operation.OwnerId != operation.OwnerId || change.Operation.CreatedAt != operation.CreatedAt)
        {
            return CancelConflict("executionChanged");
        }

        return change.Operation.Status == OperationStatus.Cancelled
            ? AdminServiceResult<OperationResponse>.Ok(ToResponse(change.Operation, evidence))
            : CancelConflict("notQueued");
    }

    private static AdminServiceResult<OperationResponse> CancelConflict(string reason)
    {
        return AdminServiceResult<OperationResponse>.Fail("This operation cannot be cancelled.", new OperationCancelConflictResponse(reason), ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }

    public async Task<AdminServiceResult<IReadOnlyList<OperationSummaryResponse>>> ListAsync(
        string node,
        int limit,
        DateTimeOffset? before,
        AdminActor? actor,
        CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 100)
        {
            return AdminServiceResult<IReadOnlyList<OperationSummaryResponse>>.ValidationError("limit", Resources.Localization.API.invalid_value);
        }

        OperationEvidence evidence = new(database, actor, node);
        IReadOnlyList<ControlOperation> operations = await operationQueue.ListAsync(node, limit, before, cancellationToken, evidence);
        return AdminServiceResult<IReadOnlyList<OperationSummaryResponse>>.Ok(operations.Select(item => ToSummaryResponse(item, evidence)).ToArray());
    }

    public async Task<AdminServiceResult<OperationPageResponse>> PageAsync(
        string node,
        OperationPageQuery query,
        AdminActor? actor,
        CancellationToken cancellationToken)
    {
        try
        {
            OperationEvidence evidence = new(database, actor, node);
            OperationPage page = await operationQueue.ListPageAsync(node, query, cancellationToken, evidence);
            OperationSummaryResponse[] items = page.Items.Select(item => ToSummaryResponse(item, evidence)).ToArray();
            return AdminServiceResult<OperationPageResponse>.Ok(new OperationPageResponse(items, page.HasMore, page.NextCursor, page.ScanLimitReached));
        }
        catch (OperationPageException exception)
        {
            ResponseCode code = exception.HttpStatusCode == StatusCodes.Status409Conflict ? ResponseCode.Conflict : ResponseCode.RequestError;
            return AdminServiceResult<OperationPageResponse>.Fail(exception.Message, code, exception.HttpStatusCode);
        }
    }

    public async Task<AdminServiceResult<OperationPendingResponse>> PendingAsync(
        string node,
        string kind,
        string? after,
        int limit,
        AdminActor? actor,
        CancellationToken cancellationToken)
    {
        if (kind is not ("creation" or "upload") || limit is < 1 or > 100 || (after is not null && !Guid.TryParseExact(after, "N", out _)))
        {
            return AdminServiceResult<OperationPendingResponse>.ValidationError("pending", Resources.Localization.API.invalid_value);
        }

        OperationEvidence evidence = new(database, actor, node);
        return AdminServiceResult<OperationPendingResponse>.Ok(await evidence.PendingAsync(kind, after?.ToLowerInvariant(), limit, cancellationToken));
    }

    public async Task<AdminServiceResult<OperationResponse>> GetAsync(
        string node,
        string id,
        int waitSeconds,
        AdminActor? actor,
        CancellationToken cancellationToken)
    {
        if (waitSeconds is < 0 or > 30)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("waitSeconds", Resources.Localization.API.invalid_wait_seconds);
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(waitSeconds);
        OperationEvidence evidence = new(database, actor, node);
        ControlOperation? operation;
        do
        {
            operation = await operationQueue.GetAsync(id, cancellationToken, node, evidence);
            if (operation is null)
            {
                if (await evidence.FindExpiredAsync(id, cancellationToken) is { } intentId)
                {
                    return AdminServiceResult<OperationResponse>.Fail(
                        Resources.Localization.API.resource_not_found,
                        new ProvisioningIntentReferenceResponse(intentId),
                        ResponseCode.NotFound,
                        StatusCodes.Status404NotFound);
                }

                return AdminServiceResult<OperationResponse>.NotFound();
            }

            if (operation.Status is not (OperationStatus.Queued or OperationStatus.Running) || DateTimeOffset.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        while (true);

        lock (operation)
        {
            return AdminServiceResult<OperationResponse>.Ok(ToResponse(operation, evidence));
        }
    }

    private static OperationSummaryResponse ToSummaryResponse(ControlOperation operation, OperationEvidence evidence)
    {
        return new(
            operation.Id,
            operation.Type,
            operation.Node,
            operation.Status,
            OperationTimeline.Code(operation),
            OperationTimeline.Error(operation),
            operation.CreatedAt,
            operation.CompletedAt,
            operation.Actor,
            operation.Target,
            operation.StartedAt)
        {
            ProvisioningIntentId = evidence.IntentId(operation),
        };
    }

    private static OperationResponse ToResponse(ControlOperation operation, OperationEvidence evidence)
    {
        return new(
            operation.Id,
            operation.Type,
            operation.Node,
            operation.Status,
            evidence.Result(operation),
            OperationTimeline.Code(operation),
            OperationTimeline.Error(operation),
            operation.CreatedAt,
            operation.CompletedAt,
            operation.Actor,
            operation.Target,
            operation.StartedAt)
        {
            ProvisioningIntentId = evidence.IntentId(operation),
            Steps = OperationTimeline.Steps(operation),
        };
    }
}

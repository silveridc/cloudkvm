using Control.Images;
using Control.Interface;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using RpcImageUploadMetadata = Kvm.Protos.ImageUploadMetadata;

namespace Control.Services;

public sealed class ImageManagementService(
    ImageArtifactStore store,
    ResourceStore resources,
    IClusterClientFactory clients,
    ILogger<ImageManagementService> logger)
{
    public async Task<AdminServiceResult<IReadOnlyList<ImageVersion>>> ListVersionsAsync(AdminActor actor, int limit, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<ImageVersion>>.Ok(await store.ListVersionsAsync(actor, limit, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageVersion>> GetVersionAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<ImageVersion>.Ok(await store.GetVersionAsync(id, actor, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageVersion>> CreateVersionAsync(ImageVersionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        ImageVersion version = await store.CreateVersionAsync(input, actor, correlation, cancellationToken);
        return AdminServiceResult<ImageVersion>.Ok(version, $"/images/versions/{Uri.EscapeDataString(version.VersionId)}");
    }

    public async Task<AdminServiceResult<ImageVersion>> UpdateVersionAsync(string id, ImageVersionStateInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<ImageVersion>.Ok(await store.SetEnabledAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<IReadOnlyList<ImageNodeReplica>>> ListReplicasAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<ImageNodeReplica>>.Ok(await store.ListReplicasAsync(id, actor, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> GetUploadAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<ImageUploadIntent>.Ok(await store.GetUploadAsync(id, actor, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> CancelUploadAsync(string id, ImageRevisionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<ImageUploadIntent>.Ok(await store.CancelUploadAsync(id, input.Revision, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageDirectoryResponse>> GetDirectoryAsync(string node, AdminActor actor, CancellationToken cancellationToken)
    {
        try
        {
            ImageInspectionResult inspected = await InspectAsync(actor, node, null, cancellationToken);
            return AdminServiceResult<ImageDirectoryResponse>.Ok(new ImageDirectoryResponse(inspected.Inspection.Directory));
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<ImageDirectoryResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> RegisterPathAsync(
        ImagePathRegistrationInput input,
        string? rawIdempotencyKey,
        AdminActor actor,
        string correlation,
        CancellationToken cancellationToken)
    {
        if (!OperationSubmissionService.TryValidateIdempotencyKey(rawIdempotencyKey, out string key, out string errorMessage))
        {
            return AdminServiceResult<ImageUploadIntent>.ValidationError("Idempotency-Key", errorMessage);
        }

        if (string.IsNullOrWhiteSpace(input.Path) || input.Path.Length > 4096 || input.Path.Any(char.IsControl))
        {
            return AdminServiceResult<ImageUploadIntent>.ValidationError("path", "Supply a qcow2 filename or its absolute path on the node.");
        }

        try
        {
            ImageInspectionResult inspected = await InspectAsync(actor, input.Node, input.Path, cancellationToken);
            NodeInventoryReply inventory = await inspected.Client.GetNodeInventoryAsync(new NodeInventoryRequest(), deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: cancellationToken);
            if (!inventory.ImageDirectoryAvailable || !inventory.Images.Any(image => image.File == inspected.Inspection.FileName && image.Qcow2HeaderValid
                && image.FileSizeBytes == (ulong)inspected.Inspection.SizeBytes && image.HasVirtualSizeBytes && image.VirtualSizeBytes == (ulong)inspected.Inspection.VirtualSizeBytes))
            {
                throw new ResourceException("The inspected file is missing from the node inventory or has changed.", StatusCodes.Status409Conflict);
            }

            ImageUploadIntent upload = await store.BeginPathRegistrationAsync(input, inspected.Node.Id, inspected.Inspection, key, actor, correlation, cancellationToken);
            return await CompleteRegistrationAsync(upload, actor, inspected.Client, correlation, cancellationToken);
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return AdminServiceResult<ImageUploadIntent>.ValidationError("path", "Only a direct qcow2 file in the configured template directory can be registered.");
        }
        catch (RpcException exception) when (exception.StatusCode is Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.NotFound)
        {
            throw new ResourceException("Check the template path, file ownership, permissions and standalone qcow2 format.", StatusCodes.Status409Conflict);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<ImageUploadIntent>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> ReconcileUploadAsync(
        string id,
        ImageRevisionInput input,
        AdminActor actor,
        string correlation,
        CancellationToken cancellationToken)
    {
        ImageUploadIntent upload = await store.GetUploadAsync(id, actor, cancellationToken);
        if (input.Revision != upload.Revision)
        {
            throw new ResourceException("The upload changed; reload its current revision.", StatusCodes.Status409Conflict);
        }

        if (upload.Status is ImageUploadStatus.Pending or ImageUploadStatus.Cancelled or ImageUploadStatus.Ready or ImageUploadStatus.Failed)
        {
            return AdminServiceResult<ImageUploadIntent>.Ok(upload);
        }

        if (!clients.TryCreate(upload.Node, upload.NodeId, upload.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The original bound node agent is unavailable; no replacement agent can resolve this attempt.", StatusCodes.Status409Conflict);
        }

        ImageTransferReceiptReply receipt = await client.GetImageTransferReceiptAsync(
            new ImageTransferReceiptRequest
            {
                UploadId = upload.UploadId,
                ExpectedAgentId = upload.AgentId,
            },
            cancellationToken: cancellationToken);
        ValidateReceipt(upload, receipt);
        if (receipt.State.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && receipt.PublicationIntent)
        {
            receipt = await client.GetImageTransferReceiptAsync(
                new ImageTransferReceiptRequest
                {
                    UploadId = upload.UploadId,
                    ExpectedAgentId = upload.AgentId,
                    Reconcile = true,
                },
                cancellationToken: cancellationToken);
            ValidateReceipt(upload, receipt);
        }

        if (receipt.State.Equals("Ready", StringComparison.OrdinalIgnoreCase))
        {
            return AdminServiceResult<ImageUploadIntent>.Ok(await RecordReadyAsync(upload, receipt, actor, correlation, cancellationToken));
        }

        if (IsReleasedFailure(receipt))
        {
            return AdminServiceResult<ImageUploadIntent>.Ok(await store.RecordFailedAsync(id, TerminalEvidence(receipt), actor, correlation, cancellationToken));
        }

        if (receipt.State.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return AdminServiceResult<ImageUploadIntent>.Ok(await store.MarkUnknownAsync(id, actor, correlation, cancellationToken));
        }

        // A read of a still-active attempt is not evidence that it failed; do not disrupt its live writer.
        return AdminServiceResult<ImageUploadIntent>.Ok(upload);
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> AbortUploadAsync(
        string id,
        ImageRevisionInput input,
        AdminActor actor,
        string correlation,
        CancellationToken cancellationToken)
    {
        ImageUploadIntent upload = await store.GetUploadAsync(id, actor, cancellationToken);
        if (input.Revision != upload.Revision)
        {
            throw new ResourceException("The upload changed; reload its current revision.", StatusCodes.Status409Conflict);
        }

        if (upload.Status is ImageUploadStatus.Ready or ImageUploadStatus.Cancelled or ImageUploadStatus.Failed)
        {
            return AdminServiceResult<ImageUploadIntent>.Ok(upload);
        }

        if (upload.Status == ImageUploadStatus.Pending)
        {
            throw new ResourceException("Cancel an upload that has never started; abort requires a durable node attempt.", StatusCodes.Status409Conflict);
        }

        if (!clients.TryCreate(upload.Node, upload.NodeId, upload.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The original bound node agent is unavailable; the reservation cannot be released.", StatusCodes.Status409Conflict);
        }

        upload = await store.AuthorizeAbortAsync(id, input.Revision, actor, correlation, cancellationToken);
        ImageTransferReceiptRequest request = new()
        {
            UploadId = upload.UploadId,
            ExpectedAgentId = upload.AgentId,
            Metadata = Metadata(upload),
        };
        if (upload.ExistingFileName is not null)
        {
            request.ExistingFileName = upload.ExistingFileName;
        }

        ImageTransferReceiptReply receipt = await client.AbortImageTransferAsync(request, cancellationToken: cancellationToken);
        ValidateReceipt(upload, receipt);
        if (IsReleasedFailure(receipt))
        {
            using CancellationTokenSource persist = new(TimeSpan.FromSeconds(15));
            return AdminServiceResult<ImageUploadIntent>.Ok(await store.RecordFailedAsync(id, TerminalEvidence(receipt), actor, correlation, persist.Token));
        }

        // A disconnected or refused abort is never treated as a terminal cleanup proof.
        return AdminServiceResult<ImageUploadIntent>.Ok(await store.MarkUnknownAsync(id, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<ImageUploadIntent>> RegisterExistingAsync(
        ImageExistingRegistrationInput input,
        string? rawIdempotencyKey,
        AdminActor actor,
        string correlation,
        CancellationToken cancellationToken)
    {
        if (!actor.IsSuperAdministrator)
        {
            throw new ResourceException("Only the builtin administrator can register existing discovered images.", StatusCodes.Status403Forbidden);
        }

        if (!OperationSubmissionService.TryValidateIdempotencyKey(rawIdempotencyKey, out string key, out string errorMessage))
        {
            return AdminServiceResult<ImageUploadIntent>.ValidationError("Idempotency-Key", errorMessage);
        }

        NodeResource node = await resources.GetNodeIdentityAsync(input.Node, cancellationToken);
        if (!node.Enabled || node.Maintenance || node.AgentId is null || !clients.TryCreate(node.Name, node.Id, node.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The node or its confirmed agent is unavailable.", StatusCodes.Status409Conflict);
        }

        NodeInventoryReply inventory = await client.GetNodeInventoryAsync(new NodeInventoryRequest(), cancellationToken: cancellationToken);
        if (!inventory.ImageDirectoryAvailable || !inventory.Images.Any(image => image.File == input.FileName))
        {
            throw new ResourceException("Select an image basename discovered in this node's configured image root.", StatusCodes.Status400BadRequest);
        }

        ImageUploadIntent upload = await store.BeginExistingRegistrationAsync(input, key, actor, correlation, cancellationToken);
        if (upload.NodeId != node.Id || upload.AgentId != node.AgentId)
        {
            throw new ResourceException("The node or its agent changed during image registration.", StatusCodes.Status409Conflict);
        }

        return await CompleteRegistrationAsync(upload, actor, client, correlation, cancellationToken);
    }

    private async Task<ImageInspectionResult> InspectAsync(AdminActor actor, string nodeName, string? path, CancellationToken cancellationToken)
    {
        if (!actor.IsSuperAdministrator || !actor.Can("images.manage") || !actor.Can("images.upload", nodeName) || !actor.Can("inventory.read", nodeName))
        {
            throw new ResourceException("Only the builtin administrator can register node images.", StatusCodes.Status403Forbidden);
        }

        NodeResource node = await resources.GetNodeIdentityAsync(nodeName, cancellationToken);
        if (!node.Enabled || (path is not null && node.Maintenance) || node.AgentId is null
            || !clients.TryCreate(node.Name, node.Id, node.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The node or its confirmed agent is unavailable.", StatusCodes.Status409Conflict);
        }

        InspectImagePathRequest request = new() { ExpectedAgentId = node.AgentId };
        if (path is not null)
        {
            request.Path = path;
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(path is null ? 15 : 240);
        InspectImagePathReply reply = await client.InspectImagePathAsync(request, deadline: deadline, cancellationToken: cancellationToken);
        if (reply.AgentId != node.AgentId || !reply.Directory.StartsWith('/') || reply.Directory.Any(char.IsControl))
        {
            throw new ResourceException("The node returned an invalid agent or directory.", StatusCodes.Status409Conflict);
        }

        return new ImageInspectionResult(node, client, reply);
    }

    private async Task<AdminServiceResult<ImageUploadIntent>> CompleteRegistrationAsync(
        ImageUploadIntent upload,
        AdminActor actor,
        ClusterAgent.ClusterAgentClient client,
        string correlation,
        CancellationToken cancellationToken)
    {
        if (upload.Status != ImageUploadStatus.Pending)
        {
            // A retry never re-runs validation or registration that might already have completed.
            return AdminServiceResult<ImageUploadIntent>.Ok(upload);
        }

        try
        {
            upload = await store.BeginTransferAsync(upload.UploadId, upload.Revision, actor, correlation, cancellationToken);
        }
        catch (ResourceException exception) when (exception.StatusCode == StatusCodes.Status409Conflict)
        {
            // An identical concurrent request may have already started this exact attempt.
            ImageUploadIntent current = await store.GetUploadAsync(upload.UploadId, actor, cancellationToken);
            if (current.Status == ImageUploadStatus.Pending)
            {
                throw;
            }

            return AdminServiceResult<ImageUploadIntent>.Ok(current);
        }

        try
        {
            ImageTransferReceiptReply receipt = await client.RegisterExistingImageAsync(
                new RegisterExistingImageRequest
                {
                    Metadata = Metadata(upload),
                    FileName = upload.ExistingFileName!,
                },
                cancellationToken: cancellationToken);
            ValidateReceipt(upload, receipt);
            if (!receipt.State.Equals("Ready", StringComparison.OrdinalIgnoreCase))
            {
                throw new ResourceException("The existing image did not produce a verified Ready receipt.", StatusCodes.Status409Conflict);
            }

            // Admission is atomic and can recover the same Ready receipt after a lost registration reply.
            using CancellationTokenSource persist = new(TimeSpan.FromSeconds(15));
            upload = await RecordReadyAsync(upload, receipt, actor, correlation, persist.Token);
            return AdminServiceResult<ImageUploadIntent>.Ok(upload);
        }
        catch
        {
            ImageUploadIntent? reconciled = await TryRecordTransferOutcomeAsync(upload, actor, correlation);
            if (reconciled is not null)
            {
                return AdminServiceResult<ImageUploadIntent>.Ok(reconciled);
            }

            throw;
        }
    }

    private async Task<ImageUploadIntent?> TryRecordTransferOutcomeAsync(ImageUploadIntent upload, AdminActor actor, string correlation)
    {
        using CancellationTokenSource reconcile = new(TimeSpan.FromSeconds(15));
        try
        {
            if (clients.TryCreate(upload.Node, upload.NodeId, upload.AgentId, out ClusterAgent.ClusterAgentClient? client) && client is not null)
            {
                ImageTransferReceiptReply receipt = await client.GetImageTransferReceiptAsync(
                    new ImageTransferReceiptRequest
                    {
                        UploadId = upload.UploadId,
                        ExpectedAgentId = upload.AgentId,
                    },
                    cancellationToken: reconcile.Token);
                ValidateReceipt(upload, receipt);
                if (receipt.State.Equals("Ready", StringComparison.OrdinalIgnoreCase) && (upload.Status == ImageUploadStatus.Publishing || upload.ExistingFileName is not null))
                {
                    ImageUploadIntent current = upload.ExistingFileName is null
                        ? upload
                        : await store.GetUploadAsync(upload.UploadId, actor, reconcile.Token);
                    return await RecordReadyAsync(current, receipt, actor, correlation, reconcile.Token);
                }

                if (IsReleasedFailure(receipt))
                {
                    return await store.RecordFailedAsync(upload.UploadId, TerminalEvidence(receipt), actor, correlation, reconcile.Token);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Image receipt lookup could not establish a terminal outcome for upload {UploadId}; its reservation is retained.", upload.UploadId);
        }

        try
        {
            using CancellationTokenSource persist = new(TimeSpan.FromSeconds(15));
            return await store.MarkUnknownAsync(upload.UploadId, actor, correlation, persist.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Image upload {UploadId} could not be marked unknown; its existing durable reservation is retained.", upload.UploadId);
            return null;
        }
    }

    private Task<ImageUploadIntent> RecordReadyAsync(ImageUploadIntent upload, ImageTransferReceiptReply receipt, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        ValidateReceipt(upload, receipt);
        if (!receipt.State.Equals("Ready", StringComparison.OrdinalIgnoreCase) || !receipt.PublicationIntent || receipt.ReservedBytes != 0 || receipt.BytesWritten != upload.SizeBytes)
        {
            throw new ResourceException("A complete verified Ready publication receipt is required.", StatusCodes.Status409Conflict);
        }

        return upload.ExistingFileName is null
            ? store.RecordPublishedAsync(upload.UploadId, upload.Revision, Evidence(receipt), actor, correlation, cancellationToken)
            : store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, Evidence(receipt), actor, correlation, cancellationToken);
    }

    private static RpcImageUploadMetadata Metadata(ImageUploadIntent upload)
    {
        return new RpcImageUploadMetadata
        {
            UploadId = upload.UploadId,
            VersionId = upload.VersionId,
            ExpectedAgentId = upload.AgentId,
            PhysicalSizeBytes = upload.SizeBytes,
            Sha256 = upload.Sha256,
            AttemptId = upload.AttemptId,
            VirtualSizeBytes = checked((ulong)upload.VirtualSizeBytes),
        };
    }

    private static void ValidateReceipt(ImageUploadIntent upload, ImageTransferReceiptReply receipt)
    {
        if (receipt.UploadId != upload.UploadId || receipt.AttemptId != upload.AttemptId || receipt.VersionId != upload.VersionId || receipt.AgentId != upload.AgentId || receipt.Sha256 != upload.Sha256 || receipt.PhysicalSizeBytes != upload.SizeBytes || receipt.BytesWritten < 0 || receipt.BytesWritten > upload.SizeBytes)
        {
            throw new ResourceException("The authenticated node receipt does not match the exact upload attempt.", StatusCodes.Status409Conflict);
        }
    }

    private static ImageReplicaEvidence Evidence(ImageTransferReceiptReply receipt)
    {
        return new ImageReplicaEvidence(receipt.UploadId, receipt.AttemptId, receipt.VersionId, receipt.AgentId, receipt.FileName, receipt.Sha256, receipt.PhysicalSizeBytes, checked((long)receipt.VirtualSizeBytes), receipt.FileIdentity, receipt.ValidationVersion);
    }

    private static ImageTerminalEvidence TerminalEvidence(ImageTransferReceiptReply receipt)
    {
        return new ImageTerminalEvidence(receipt.UploadId, receipt.AttemptId, receipt.VersionId, receipt.AgentId, receipt.Sha256, receipt.PhysicalSizeBytes, receipt.PublicationIntent, receipt.ReservedBytes);
    }

    private static bool IsReleasedFailure(ImageTransferReceiptReply receipt)
    {
        return receipt.State.Equals("Failed", StringComparison.OrdinalIgnoreCase) && !receipt.PublicationIntent && receipt.ReservedBytes == 0;
    }

    private sealed record ImageInspectionResult(NodeResource Node, ClusterAgent.ClusterAgentClient Client, InspectImagePathReply Inspection);
}

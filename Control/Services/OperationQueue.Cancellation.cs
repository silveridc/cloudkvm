using Control.Model;
using Control.Security;

namespace Control.Services;

public sealed partial class OperationQueue
{
    internal async Task<ControlOperation?> GetCancellationCandidateAsync(string node, string id, CancellationToken cancellationToken)
    {
        ControlOperation? operation = await _operationCache.GetAsync(id, cancellationToken);
        return operation is not null && operation.Node.Equals(node, StringComparison.OrdinalIgnoreCase) ? operation : null;
    }

    internal Task NormalizeCancellationAsync(ControlOperation operation)
    {
        return NormalizeForReadAsync(operation);
    }

    internal async Task<OperationStateChange> CancelAsync(ControlOperation operation, AdminActor actor, CancellationToken cancellationToken)
    {
        // This audit is the authorization gate. A concurrent start can still win after it commits.
        if (_auditWriter is not null)
        {
            AuditEntry entry = OperationAuditMetadata.Entry(operation, "cancelRequested") with
            {
                ActorId = actor.Id,
                ActorName = actor.UserName,
                Action = "operation.cancel",
            };
            await _auditWriter.WriteOnceAsync(OperationAuditMetadata.EventKey(operation, $"cancelRequested:{actor.Id}"), entry, cancellationToken);
        }

        ControlOperation cancelled = (OperationCacheEntry.From(operation) with
        {
            Status = OperationStatus.Cancelled,
            Result = null,
            GrpcStatusCode = null,
            Error = null,
            StartedAt = null,
            CompletedAt = DateTimeOffset.UtcNow,
            Stages = [new(OperationStage.Queue, operation.CreatedAt)],
        }).ToOperation();
        OperationStateChange change = await _operationCache.TransitionAsync(cancelled, OperationStatus.Queued, 1, cancellationToken);
        if (change.Operation is { } current)
        {
            await NormalizeForReadAsync(current);
        }

        return change;
    }

    internal async Task<bool> TryStartAsync(ControlOperation operation)
    {
        if (!_operationCache.Owns(operation))
        {
            return false;
        }

        DateTimeOffset started = DateTimeOffset.UtcNow;
        ControlOperation running = (OperationCacheEntry.From(operation) with
        {
            Status = OperationStatus.Running,
            StartedAt = started,
            Stages = [new(OperationStage.Prepare, started)],
        }).ToOperation();
        OperationStateChange change = await _operationCache.TransitionAsync(running, OperationStatus.Queued, 1);
        if (change.Operation is { } current && SameExecution(current, operation))
        {
            CopyState(current, operation);
            if (!change.Applied)
            {
                await NormalizeForReadAsync(operation);
                if (operation.Status == OperationStatus.Queued)
                {
                    // A lease can recover between the rejected claim and normalization. Never silently drop its delegate.
                    throw new InvalidOperationException("The operation could not be claimed for execution.");
                }
            }
        }

        return change.Applied;
    }

    internal async Task ObserveCancellationsAsync(CancellationToken cancellationToken)
    {
        // Free slots on the owner even while all execution workers are busy with other operations.
        foreach (ControlOperation local in _localOperations.Values)
        {
            if (local.Status == OperationStatus.Running)
            {
                continue;
            }

            ControlOperation? current = await _operationCache.GetAsync(local.Id, cancellationToken);
            if (current is not null && SameExecution(current, local) && current.CompletedAt is not null)
            {
                ObserveTerminal(current);
                await AuditTerminalSafelyAsync(current);
            }
        }
    }

    private void ObserveTerminal(ControlOperation operation)
    {
        if (operation.CompletedAt is null)
        {
            return;
        }

        operation.Completion.TrySetResult();
        lock (_queueLock)
        {
            if (operation.Status is OperationStatus.Cancelled or OperationStatus.Aborted
                && _localOperations.TryGetValue(operation.Id, out ControlOperation? local) && SameExecution(operation, local))
            {
                CopyState(operation, local);
                local.Completion.TrySetResult();
                _localOperations.TryRemove(new KeyValuePair<string, ControlOperation>(local.Id, local));
                if (operation.StartedAt is null)
                {
                    ReleaseQueueSlot(local);
                }
            }
        }
    }

    private static bool SameExecution(ControlOperation left, ControlOperation right)
    {
        return left.Id == right.Id && left.OwnerId == right.OwnerId && left.CreatedAt == right.CreatedAt;
    }

    private static void CopyState(ControlOperation source, ControlOperation target)
    {
        lock (target)
        {
            target.Status = source.Status;
            target.StartedAt = source.StartedAt;
            target.CompletedAt = source.CompletedAt;
            target.Result = source.Result;
            target.GrpcStatusCode = source.GrpcStatusCode;
            target.Error = source.Error;
            target.Stages = source.Stages;
        }

        if (target.CompletedAt is not null)
        {
            target.Completion.TrySetResult();
        }
    }
}

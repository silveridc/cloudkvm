using Control.Model;
using Control.Resources;
using Control.Security;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Control.Services;

// Capacity includes running work: slots are held until operations reach a terminal state.
public sealed class OperationQueue
{
    private readonly OperationCache _operationCache;
    private readonly AuditWriter? _auditWriter;
    private readonly AccessStore? _accessStore;
    private readonly INodeRegistry? _nodeRegistry;
    private readonly ILogger<OperationQueue>? _logger;
    private readonly ConcurrentDictionary<string, ControlOperation> _localOperations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _queueSlots;
    private readonly Channel<OperationWorkItem> _queue;

    public OperationQueue(
        OperationCache operationCache,
        IOptions<Model.Options.OperationOptions> options,
        AuditWriter? auditWriter = null,
        AccessStore? accessStore = null,
        INodeRegistry? nodeRegistry = null,
        ILogger<OperationQueue>? logger = null)
    {
        _operationCache = operationCache;
        _auditWriter = auditWriter;
        _accessStore = accessStore;
        _nodeRegistry = nodeRegistry;
        _logger = logger;
        int capacity = Math.Clamp(options.Value.QueueCapacity, 1, 4096);
        _queueSlots = new SemaphoreSlim(capacity, capacity);
        _queue = Channel.CreateBounded<OperationWorkItem>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
        });
    }

    // Resolve duplicates before checking capacity so retries can reuse an operation even when full.
    public async Task<OperationReservation> EnqueueAsync(
        string idempotencyKey,
        string fingerprint,
        string type,
        string node,
        Func<CancellationToken, Task<object?>> work,
        CancellationToken cancellationToken,
        OperationActorMetadata? actor = null,
        string? correlationId = null,
        string? target = null)
    {
        OperationReservation? existing = await _operationCache.LookupAsync(node, type, idempotencyKey, fingerprint, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        if (!await _queueSlots.WaitAsync(0, cancellationToken))
        {
            return new OperationReservation(OperationEnqueueResult.QueueFull, null);
        }

        OperationReservation reservation;
        try
        {
            reservation = await _operationCache.ReserveAsync(
                node,
                type,
                idempotencyKey,
                fingerprint,
                cancellationToken,
                actor,
                correlationId,
                target);
        }
        catch
        {
            _queueSlots.Release();
            throw;
        }

        if (reservation.Result != OperationEnqueueResult.Created || reservation.Operation is null)
        {
            _queueSlots.Release();
            return reservation;
        }

        ControlOperation operation = reservation.Operation;
        try
        {
            // The database and Redis cannot commit atomically. This gate precedes local execution; a crash can still lose the delegate.
            await AuditPhaseAsync(operation, "accepted", "accepted", cancellationToken);
        }
        catch
        {
            try
            {
                await _operationCache.ReleaseAsync(operation, CancellationToken.None);
            }
            finally
            {
                _queueSlots.Release();
            }

            throw;
        }

        _localOperations[operation.Id] = operation;
        if (_queue.Writer.TryWrite(new OperationWorkItem(operation, work)))
        {
            return reservation;
        }

        _localOperations.TryRemove(operation.Id, out _);
        operation.Status = OperationStatus.Aborted;
        operation.CompletedAt = DateTimeOffset.UtcNow;
        await AuditTerminalSafelyAsync(operation);
        try
        {
            await _operationCache.ReleaseAsync(operation, CancellationToken.None);
        }
        finally
        {
            _queueSlots.Release();
        }

        return new OperationReservation(OperationEnqueueResult.QueueFull, null);
    }

    public async Task<ControlOperation?> GetAsync(string id, CancellationToken cancellationToken, string? expectedNode = null)
    {
        return await GetAsync(id, cancellationToken, expectedNode, null);
    }

    internal async Task<ControlOperation?> GetAsync(string id, CancellationToken cancellationToken, string? expectedNode, OperationEvidence? evidence)
    {
        ControlOperation? operation = _localOperations.TryGetValue(id, out ControlOperation? local)
            ? local
            : await _operationCache.GetAsync(id, cancellationToken);
        if (operation is not null && expectedNode is not null && !string.Equals(operation.Node, expectedNode, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (operation is not null)
        {
            if (evidence is not null)
            {
                await evidence.AuthorizeAsync([operation], cancellationToken);
                if (!evidence.Visible(operation))
                {
                    return null;
                }
            }

            await NormalizeForReadAsync(operation);
        }

        return operation;
    }

    public async Task<IReadOnlyList<ControlOperation>> ListAsync(
        string node,
        int limit,
        DateTimeOffset? before,
        CancellationToken cancellationToken = default)
    {
        return await ListAsync(node, limit, before, cancellationToken, null);
    }

    internal async Task<IReadOnlyList<ControlOperation>> ListAsync(string node, int limit, DateTimeOffset? before, CancellationToken cancellationToken, OperationEvidence? evidence)
    {
        IReadOnlyList<ControlOperation> operations = await _operationCache.ListAsync(node, evidence is null ? limit : 100, before, cancellationToken);
        if (evidence is not null)
        {
            await evidence.AuthorizeAsync(operations, cancellationToken);
            operations = operations.Where(evidence.Visible).Take(limit).ToArray();
        }

        foreach (ControlOperation operation in operations)
        {
            await NormalizeForReadAsync(operation);
        }

        return operations;
    }

    public Task<OperationPage> ListPageAsync(string node, OperationPageQuery query, CancellationToken cancellationToken = default)
    {
        return _operationCache.ListPageAsync(node, query, cancellationToken, NormalizeForReadAsync);
    }

    internal Task<OperationPage> ListPageAsync(string node, OperationPageQuery query, CancellationToken cancellationToken, OperationEvidence evidence)
    {
        return _operationCache.ListPageAsync(node, query, cancellationToken, NormalizeForReadAsync, batch => evidence.AuthorizeAsync(batch, cancellationToken), evidence.Visible);
    }

    private async Task NormalizeForReadAsync(ControlOperation operation)
    {
        if (operation.Status is OperationStatus.Queued or OperationStatus.Running && !await _operationCache.IsOwnerAliveAsync(operation.OwnerId))
        {
            if (operation.Status == OperationStatus.Queued)
            {
                operation.Stages = [new(OperationStage.Queue, operation.CreatedAt)];
            }

            operation.Status = OperationStatus.Aborted;
            operation.GrpcStatusCode = Grpc.Core.StatusCode.Aborted.ToString();
            operation.Error = Resources.Localization.API.operation_owner_lost;
            operation.CompletedAt = DateTimeOffset.UtcNow;
            await SaveAsync(operation, CancellationToken.None);
        }
        else if (operation.CompletedAt is not null)
        {
            await AuditTerminalSafelyAsync(operation);
        }
    }

    public IAsyncEnumerable<OperationWorkItem> ReadAllAsync(CancellationToken cancellationToken)
    {
        return _queue.Reader.ReadAllAsync(cancellationToken);
    }

    // Called by a worker only after the operation reaches a terminal state.
    public void ReleaseQueueSlot()
    {
        _queueSlots.Release();
    }

    public async Task<bool> IsOwnerAliveAsync(string ownerId)
    {
        return await _operationCache.IsOwnerAliveAsync(ownerId);
    }

    // Persist terminal state before removing the process-local instance; audit failures never rewrite the host outcome.
    public async Task SaveAsync(ControlOperation operation, CancellationToken cancellationToken = default)
    {
        try
        {
            await _operationCache.SetAsync(operation, cancellationToken);
            if (operation.CompletedAt is not null)
            {
                _localOperations.TryRemove(operation.Id, out _);
            }
        }
        finally
        {
            if (operation.CompletedAt is not null)
            {
                await AuditTerminalSafelyAsync(operation);
            }
        }
    }

    public async Task PrepareExecutionAsync(ControlOperation operation, CancellationToken cancellationToken = default)
    {
        await AuditPhaseAsync(operation, "started", "started", cancellationToken);
        string? permission = OperationAuditMetadata.Permission(operation.Type);
        if (permission is null || operation.Actor is not { } actor || string.IsNullOrWhiteSpace(actor.Id)
            || _accessStore is null || !await _accessStore.CanExecuteAsync(actor.Id, permission, operation.Node, cancellationToken))
        {
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied, "The administrator can no longer execute this operation."));
        }

        if (_nodeRegistry is not null)
        {
            if (!_nodeRegistry.TryGetNode(operation.Node, out NodeConnection? node) || node is null)
            {
                throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "The node is disabled or unavailable."));
            }

            if (node.Maintenance)
            {
                throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.FailedPrecondition, "The node is in maintenance mode."));
            }
        }
    }

    private async Task AuditPhaseAsync(ControlOperation operation, string phase, string outcome, CancellationToken cancellationToken)
    {
        if (_auditWriter is not null)
        {
            await _auditWriter.WriteOnceAsync(OperationAuditMetadata.EventKey(operation, phase), OperationAuditMetadata.Entry(operation, outcome), cancellationToken);
        }
    }

    private async Task AuditTerminalSafelyAsync(ControlOperation operation)
    {
        string? outcome = operation.Status switch
        {
            OperationStatus.Succeeded => "succeeded",
            OperationStatus.Failed => "failed",
            OperationStatus.Aborted => "aborted",
            _ => null,
        };
        if (outcome is null)
        {
            return;
        }

        try
        {
            // A receipt makes concurrent owner-loss readers idempotent. Later reads retry a failed write; this is not a durable task queue.
            await AuditPhaseAsync(operation, $"terminal:{outcome}", outcome, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Unable to record terminal audit for operation {OperationId}; the operation remains {Outcome}.", operation.Id, outcome);
        }
    }
}

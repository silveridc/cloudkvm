using Control.Model;
using Control.Resources;
using Control.Security;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Control.Services;

// Capacity includes running work: slots are held until operations reach a terminal state.
public sealed partial class OperationQueue
{
    private readonly OperationCache _operationCache;
    private readonly AuditWriter? _auditWriter;
    private readonly AccessStore? _accessStore;
    private readonly INodeRegistry? _nodeRegistry;
    private readonly ILogger<OperationQueue>? _logger;
    private readonly ConcurrentDictionary<string, ControlOperation> _localOperations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _queueSlots;
    private readonly Channel<bool> _queueReady;
    private readonly object _queueLock = new();
    private readonly LinkedList<OperationWorkItem> _pending = new();
    private readonly Dictionary<ControlOperation, LinkedListNode<OperationWorkItem>> _pendingNodes = [];
    private readonly ConcurrentDictionary<ControlOperation, byte> _slotOwners = new();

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
        _queueReady = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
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

        lock (_queueLock)
        {
            _localOperations[operation.Id] = operation;
            _slotOwners.TryAdd(operation, 0);
            _pendingNodes.Add(operation, _pending.AddLast(new OperationWorkItem(operation, work)));
            _queueReady.Writer.TryWrite(true);
        }

        return reservation;
    }

    public async Task<ControlOperation?> GetAsync(string id, CancellationToken cancellationToken, string? expectedNode = null)
    {
        return await GetAsync(id, cancellationToken, expectedNode, null);
    }

    internal async Task<ControlOperation?> GetAsync(string id, CancellationToken cancellationToken, string? expectedNode, OperationEvidence? evidence)
    {
        // Redis is authoritative even on the owner: another Control may have cancelled its local delegate.
        ControlOperation? operation = await _operationCache.GetAsync(id, cancellationToken);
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
        if (operation.Status is OperationStatus.Queued or OperationStatus.Running && !await _operationCache.HasOwnerLeaseAsync(operation.OwnerId))
        {
            OperationStatus previous = operation.Status;
            ControlOperation aborted = (OperationCacheEntry.From(operation) with
            {
                Status = OperationStatus.Aborted,
                GrpcStatusCode = Grpc.Core.StatusCode.Aborted.ToString(),
                Error = Resources.Localization.API.operation_owner_lost,
                CompletedAt = DateTimeOffset.UtcNow,
                Stages = previous == OperationStatus.Queued ? [new(OperationStage.Queue, operation.CreatedAt)] : operation.Stages,
            }).ToOperation();
            OperationStateChange change = await _operationCache.TransitionAsync(aborted, previous, -1);
            if (change.Operation is { } current && SameExecution(current, operation))
            {
                CopyState(current, operation);
            }
        }

        ObserveTerminal(operation);
        if (operation.CompletedAt is not null)
        {
            await AuditTerminalSafelyAsync(operation);
        }
    }

    public async IAsyncEnumerable<OperationWorkItem> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (bool ready in _queueReady.Reader.ReadAllAsync(cancellationToken))
        {
            OperationWorkItem? item = null;
            lock (_queueLock)
            {
                if (_pending.First is { } first)
                {
                    item = first.Value;
                    _pending.RemoveFirst();
                    _pendingNodes.Remove(item.Operation);
                    if (_pending.Count > 0)
                    {
                        _queueReady.Writer.TryWrite(true);
                    }
                }
            }

            if (item is not null)
            {
                yield return item;
            }
        }
    }

    // Called by a worker only after the operation reaches a terminal state.
    public void ReleaseQueueSlot(ControlOperation? operation = null)
    {
        // The optional argument preserves manual consumers; workers always name their own slot.
        lock (_queueLock)
        {
            operation ??= _slotOwners.Keys.FirstOrDefault(item => !_pendingNodes.ContainsKey(item));
            if (operation is not null && _slotOwners.TryRemove(operation, out _))
            {
                if (_pendingNodes.Remove(operation, out LinkedListNode<OperationWorkItem>? pending))
                {
                    _pending.Remove(pending);
                }

                _queueSlots.Release();
            }
        }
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
            ControlOperation? stored = await _operationCache.GetAsync(operation.Id, cancellationToken);
            if (stored is not null && SameExecution(stored, operation))
            {
                CopyState(stored, operation);
            }

            if (operation.CompletedAt is not null)
            {
                _localOperations.TryRemove(new KeyValuePair<string, ControlOperation>(operation.Id, operation));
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
            OperationStatus.Cancelled => "cancelled",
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

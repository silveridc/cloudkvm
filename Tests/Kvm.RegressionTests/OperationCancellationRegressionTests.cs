using Control.Data.Context;
using Control.Model;
using Control.Model.Options;
using Control.Model.Response;
using Control.Security;
using Control.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Reflection;
using System.Text.Json;

public static class OperationCancellationRegressionTests
{
    private static readonly AdminActor _actor = new("cancel-owner", "owner", "Owner", "custom:power", false, ["node-a"])
    {
        Permissions = ["operation.read", "vm.power"],
    };

    private static int _hostCalls;

    public static async Task RunOperationCancellationRegressionTestsAsync()
    {
        await VerifyBackendAsync(null);
        await VerifyWorkersAsync();
        await DatabaseFixture.RunAsync("operation cancellation audit", VerifyAuditAsync, control: true);
        string? connection = Environment.GetEnvironmentVariable("KVM_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Console.WriteLine("SKIP operation cancellation Redis integration: set KVM_TEST_REDIS to a disposable Redis server.");
        }
        else
        {
            using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(connection);
            await VerifyBackendAsync(redis);
        }

        Check(Volatile.Read(ref _hostCalls) == 0, "Cancelled and unauthorized work must never invoke a host delegate.");
    }

    private static async Task VerifyBackendAsync(IConnectionMultiplexer? redis)
    {
        string prefix = $"KvmControlCancellation-{Guid.NewGuid():N}";
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        IOptions<CacheOptions> cacheOptions = Options.Create(new CacheOptions { InstanceName = prefix });
        OperationCache owner = new(memory, cacheOptions, new ControlInstance(), redis);
        OperationCache remote = redis is null ? owner : new OperationCache(memory, cacheOptions, new ControlInstance(), redis);
        IOptions<OperationOptions> options = Options.Create(new OperationOptions { QueueCapacity = 1 });
        OperationQueue queue = new(owner, options);
        OperationQueryService queries = new(queue);
        OperationQueryService other = new(new OperationQueue(remote, options));
        await owner.RefreshOwnerAsync();
        await remote.RefreshOwnerAsync();
        try
        {
            ControlOperation operation = await EnqueueAsync(queue, "cancel");
            Check((await other.CancelAsync("node-b", operation.Id, _actor with { AllNodes = true }, default)).ErrorResult?.StatusCode == 404, "Wrong node must return 404.");
            Check((await other.CancelAsync("node-a", "missing", _actor, default)).ErrorResult?.StatusCode == 404, "Unknown operation must return 404.");
            foreach (AdminActor denied in new[]
            {
                _actor with { Permissions = ["operation.read"] },
                _actor with { Permissions = ["vm.power"] },
                _actor with { Id = "someone-else" },
                _actor with { Nodes = [] },
                _actor with { Role = "administrator", Nodes = [] },
            })
            {
                Check((await other.CancelAsync("node-a", operation.Id, denied, default)).ErrorResult?.StatusCode == 403, "Cancellation must enforce both permissions, actor identity and node scope.");
            }

            AdminServiceResult<OperationResponse>[] cancelled = await Task.WhenAll(Enumerable.Range(0, 24)
                .Select(_ => other.CancelAsync("node-a", operation.Id, _actor, default)));
            Check(cancelled.All(result => result.Data is { Status: OperationStatus.Cancelled, StartedAt: null, CompletedAt: not null }), "Repeated cancellation must be HTTP-equivalent 200 with an immutable terminal result.");
            Check(cancelled.Select(result => result.Data!.CompletedAt).Distinct().Count() == 1, "Duplicate cancels must preserve the first completion time.");
            MethodInfo observe = typeof(OperationQueue).GetMethod("ObserveCancellationsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)observe.Invoke(queue, [CancellationToken.None])!;
            await operation.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check((await owner.GetAsync(operation.Id))!.Completion.Task.IsCompleted, "Cached terminal operations must expose completion.");

            // An owner object captured before the remote cancel cannot overwrite either cache record.
            ControlOperation stale = (OperationCacheEntry.From(operation) with { Status = OperationStatus.Running, CompletedAt = null }).ToOperation();
            await owner.SetAsync(stale);
            await owner.ReleaseAsync(stale);
            Check((await queries.GetAsync("node-a", operation.Id, 0, _actor, default)).Data?.Status == OperationStatus.Cancelled, "Owner reads and rollback must preserve remote cancellation.");
            OperationReservation retry = await queue.EnqueueAsync("cancel", "body", "vm.power", "NODE-A", NeverExecuteAsync, default);
            Check(retry.Result == OperationEnqueueResult.Existing && retry.Operation?.Status == OperationStatus.Cancelled, "Idempotency must reuse cancellation without creating another delegate.");

            ControlOperation next = await EnqueueAsync(queue, "next");
            for (int index = 0; index < 8; index++)
            {
                await queries.CancelAsync("node-a", operation.Id, _actor, default);
            }

            Check((await queue.EnqueueAsync("overflow", "body", "vm.power", "node-a", NeverExecuteAsync, default)).Result == OperationEnqueueResult.QueueFull, "Repeated cancellation must never double-release capacity.");
            AdminActor admin = new("root", "root", "Root", "administrator", true, []);
            Check((await queries.CancelAsync("node-a", next.Id, admin, default)).Data?.Status == OperationStatus.Cancelled, "A builtin administrator may cancel another actor's operation within scope.");

            ControlOperation batch = await EnqueueAsync(queue, "batch", "vm.power.batch");
            Check((await queries.CancelAsync("node-a", batch.Id, _actor, default)).IsSuccess, "Batch power cancellation must use vm.power permission.");
            ControlOperation upload = (await owner.ReserveAsync("node-a", "images.upload", "upload", "body", default, OperationActorMetadata.From(admin))).Operation!;
            AdminServiceResult<OperationResponse> uploadResult = await other.CancelAsync("node-a", upload.Id, admin, default);
            Check(uploadResult.ErrorResult?.StatusCode == 409 && (await owner.GetAsync(upload.Id))!.Status == OperationStatus.Queued, "Upload intent and quota must remain untouched.");
            Check((await other.CancelAsync("node-a", upload.Id, admin with { AllImageVersions = false }, default)).ErrorResult?.StatusCode == 404, "Object scope must not be bypassed by builtin role.");

            await VerifyStartRacesAsync(queue, other, owner);
            ControlOperation singleStart = await EnqueueAsync(queue, "single-start");
            bool[] starts = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => StartAsync(queue, singleStart))));
            Check(starts.Count(value => value) == 1, "Only one of sixteen competing workers may claim execution.");
            singleStart.Status = OperationStatus.Succeeded;
            singleStart.CompletedAt = DateTimeOffset.UtcNow;
            await queue.SaveAsync(singleStart);
            queue.ReleaseQueueSlot(singleStart);
            ControlOperation original = (await owner.ReserveAsync("node-a", "vm.power", "incarnation", "body", default)).Operation!;
            await owner.ReleaseAsync(original);
            await Task.Delay(1);
            ControlOperation replacement = (await owner.ReserveAsync("node-a", "vm.power", "incarnation", "body", default)).Operation!;
            original.Status = OperationStatus.Running;
            await owner.SetAsync(original);
            await owner.ReleaseAsync(original);
            Check((await owner.GetAsync(replacement.Id)) is { Status: OperationStatus.Queued } current && current.CreatedAt == replacement.CreatedAt, "An old execution must not overwrite or release a new reservation with the same ID.");
            if (redis is not null)
            {
                ControlOperation lost = await EnqueueAsync(queue, "owner-lost");
                await redis.GetDatabase().KeyDeleteAsync($"{prefix}:owner:{lost.OwnerId}");
                Check((await other.CancelAsync("node-a", lost.Id, _actor, default)).ErrorResult?.StatusCode == 409, "A lost owner must be observed as Aborted, not cancelled.");
                Check(!await StartAsync(queue, lost), "Owner lease loss must prevent a stale worker starting.");
                await owner.RefreshOwnerAsync();
                Check(!await StartAsync(queue, lost), "Restoring the lease cannot resurrect Aborted work.");
            }

            Console.WriteLine($"PASS operation cancellation {(redis is null ? "memory" : "cross-instance Redis")}: CAS races, permissions, idempotency, stale writes and capacity");
        }
        finally
        {
            if (redis is not null)
            {
                foreach (System.Net.EndPoint endpoint in redis.GetEndPoints())
                {
                    RedisKey[] keys = redis.GetServer(endpoint).Keys(pattern: $"{prefix}:*").ToArray();
                    if (keys.Length > 0)
                    {
                        await redis.GetDatabase().KeyDeleteAsync(keys);
                    }
                }
            }
        }
    }

    private static async Task VerifyStartRacesAsync(OperationQueue queue, OperationQueryService queries, OperationCache cache)
    {
        for (int index = 0; index < 64; index++)
        {
            await cache.RefreshOwnerAsync();
            ControlOperation operation = await EnqueueAsync(queue, $"race-{index}");
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> start = Task.Run(async () =>
            {
                await gate.Task;
                return await StartAsync(queue, operation);
            });
            Task<AdminServiceResult<OperationResponse>> cancel = Task.Run(async () =>
            {
                await gate.Task;
                return await queries.CancelAsync("node-a", operation.Id, _actor, default);
            });
            gate.SetResult();
            await Task.WhenAll(start, cancel);
            ControlOperation stored = (await cache.GetAsync(operation.Id))!;
            if (await start)
            {
                Check(cancel.Result.ErrorResult?.StatusCode == 409 && stored.Status == OperationStatus.Running, "A winning start must reject cancellation.");
                operation.Status = OperationStatus.Succeeded;
                operation.CompletedAt = DateTimeOffset.UtcNow;
                await queue.SaveAsync(operation);
                Check((await queries.CancelAsync("node-a", operation.Id, _actor, default)).ErrorResult?.StatusCode == 409, "Successful work is not cancellable.");
            }
            else
            {
                Check(cancel.Result.Data?.Status == OperationStatus.Cancelled && stored.StartedAt is null, "A winning cancellation must prevent claiming execution.");
            }

            queue.ReleaseQueueSlot(operation);
            queue.ReleaseQueueSlot(operation);
        }
    }

    private static async Task VerifyWorkersAsync()
    {
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationCache cache = new(memory, Options.Create(new CacheOptions()), new ControlInstance());
        IOptions<OperationOptions> options = Options.Create(new OperationOptions { QueueCapacity = 24, WorkerCount = 8 });
        OperationQueue queue = new(cache, options);
        OperationQueryService queries = new(queue);
        List<ControlOperation> cancelled = [];
        for (int index = 0; index < 24; index++)
        {
            ControlOperation item = await EnqueueAsync(queue, $"cancelled-{index}");
            await queries.CancelAsync("node-a", item.Id, _actor, default);
            cancelled.Add(item);
        }

        ControlOperation[] active = await Task.WhenAll(Enumerable.Range(0, 24).Select(index => EnqueueAsync(queue, $"active-{index}")));
        using OperationWorker workers = new(queue, options, NullLogger<OperationWorker>.Instance);
        await workers.StartAsync(default);
        try
        {
            await Task.WhenAll(active.Select(item => item.Completion.Task)).WaitAsync(TimeSpan.FromSeconds(10));
            Check(cancelled.All(item => item.Status == OperationStatus.Cancelled && item.StartedAt is null), "Multiple workers must skip every cancelled delegate.");

            // No AccessStore is provided: remaining work exercises the real worker's preparation refusal.
            Check(active.All(item => item.Status == OperationStatus.Failed && item.StartedAt is not null), "Workers must continue processing other work after cancellations.");

            // Completion precedes the final state write and slot release; wait for those without racing StopAsync.
            await WaitAsync(async () => (await cache.ListAsync("node-a", 100, null)).Count(item => item.Status == OperationStatus.Failed) == active.Length);
        }
        finally
        {
            await workers.StopAsync(default);
        }

        List<ControlOperation> replacement = [];
        for (int index = 0; index < 24; index++)
        {
            replacement.Add(await EnqueueAsync(queue, $"replacement-{index}"));
        }

        Check((await queue.EnqueueAsync("over-capacity", "body", "vm.power", "node-a", NeverExecuteAsync, default)).Result == OperationEnqueueResult.QueueFull, "Worker completion must release each slot exactly once.");
        Console.WriteLine("PASS operation cancellation: eight workers, queue compaction and exact capacity");
    }

    private static async Task VerifyAuditAsync(DatabaseFixture fixture)
    {
        ControlDatabase database = fixture.Control;
        AuditWriter audit = new(database);
        await audit.InitializeAsync();
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        CancellationAuditCache fault = new(memory);
        OperationCache cache = new(fault, Options.Create(new CacheOptions()), new ControlInstance());
        OperationQueue queue = new(cache, Options.Create(new OperationOptions()), audit);
        OperationQueryService queries = new(queue);
        ControlOperation operation = await EnqueueAsync(queue, "audit-gate");
        await DatabaseFixture.RenameTableAsync(database, "audit_events", "kvm_cancel_audit_suspended");
        try
        {
            bool failed = false;
            try
            {
                await queries.CancelAsync("node-a", operation.Id, _actor, default);
            }
            catch (Exception exception) when (TestSql.ContainsDatabaseException(exception))
            {
                failed = true;
            }

            Check(failed && (await cache.GetAsync(operation.Id))!.Status == OperationStatus.Queued, "An unavailable audit must block cancellation before CAS.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(database, "kvm_cancel_audit_suspended", "audit_events");
        }

        fault.AfterAuthorization = () => DatabaseFixture.RenameTableAsync(database, "audit_events", "kvm_cancel_audit_suspended");
        try
        {
            Check((await queries.CancelAsync("node-a", operation.Id, _actor, default)).Data?.Status == OperationStatus.Cancelled, "A first terminal audit failure must preserve successful cancellation.");
            Check((await queue.GetAsync(operation.Id, default))!.Status == OperationStatus.Cancelled, "A terminal audit retry failure must preserve Cancelled.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(database, "kvm_cancel_audit_suspended", "audit_events");
        }

        await queue.GetAsync(operation.Id, default);
        IReadOnlyList<AuditEventResponse> events = await audit.ListAsync(100, null);
        Check(
            events.Count(entry => entry.OperationId == operation.Id && entry.Outcome == "cancelRequested" && entry.Action == "operation.cancel") == 1
                && events.Count(entry => entry.OperationId == operation.Id && entry.Outcome == "cancelled") == 1,
            "Cancellation must audit the caller and deduplicate terminal events.");
    }

    private static async Task<ControlOperation> EnqueueAsync(OperationQueue queue, string key, string type = "vm.power")
    {
        OperationReservation result = await queue.EnqueueAsync(key, "body", type, "node-a", NeverExecuteAsync, default, OperationActorMetadata.From(_actor));
        return result.Result == OperationEnqueueResult.Created && result.Operation is not null ? result.Operation : throw new InvalidOperationException("Expected a free queue slot.");
    }

    private sealed class CancellationAuditCache(IDistributedCache inner) : IDistributedCache
    {
        private int _triggered;

        public Func<Task>? AfterAuthorization { get; set; }

        public byte[]? Get(string key)
        {
            return inner.Get(key);
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            return inner.GetAsync(key, token);
        }

        public void Refresh(string key)
        {
            inner.Refresh(key);
        }

        public Task RefreshAsync(string key, CancellationToken token = default)
        {
            return inner.RefreshAsync(key, token);
        }

        public void Remove(string key)
        {
            inner.Remove(key);
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            return inner.RemoveAsync(key, token);
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            inner.Set(key, value, options);
        }

        public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            using JsonDocument document = JsonDocument.Parse(value);
            if (AfterAuthorization is { } failure && document.RootElement.TryGetProperty("status", out JsonElement status)
                && status.GetInt32() == (int)OperationStatus.Cancelled && Interlocked.Exchange(ref _triggered, 1) == 0)
            {
                await failure();
            }

            await inner.SetAsync(key, value, options, token);
        }
    }

    private static Task<object?> NeverExecuteAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _hostCalls);
        throw new InvalidOperationException("Cancelled or unauthorized work must never reach its host delegate.");
    }

    private static async Task<bool> StartAsync(OperationQueue queue, ControlOperation operation)
    {
        MethodInfo method = typeof(OperationQueue).GetMethod("TryStartAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return await (Task<bool>)method.Invoke(queue, [operation])!;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

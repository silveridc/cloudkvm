using Control.Model;
using Control.Model.Options;
using Control.Model.Response;
using Control.Services;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public static class OperationPageRegressionTests
{
    public static async Task RunOperationPageRegressionTestsAsync()
    {
        await RunAsync(null);
        await VerifyExecutionFailsClosedAsync();
        string? connectionString = Environment.GetEnvironmentVariable("KVM_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.WriteLine("SKIP operations Redis: KVM_TEST_REDIS is not configured.");
            return;
        }

        using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(connectionString);
        await RunAsync(redis);
    }

    private static async Task RunAsync(IConnectionMultiplexer? redis)
    {
        string prefix = $"KvmOperationPage-{Guid.NewGuid():N}";
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        ControlInstance instance = new();
        IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
        IOptions<CacheOptions> options = Options.Create(new CacheOptions { InstanceName = prefix });
        OperationCache cache = new(memory, options, instance, redis, protection);
        OperationCache other = redis is null ? cache : new(memory, options, instance, redis, protection);
        OperationQueue queue = new(cache, Options.Create(new OperationOptions()));
        List<ControlOperation> owned = [];
        HashSet<string> nodes = new(StringComparer.Ordinal);
        DateTimeOffset created = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        string backend = redis is null ? "memory" : "Redis";
        try
        {
            async Task SeedRecordAsync(ControlOperation operation)
            {
                // Production SetAsync fences immutable execution identities. Cursor fault injection writes only this isolated fixture.
                JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
                OperationCacheEntry entry = OperationCacheEntry.From(operation);
                string operationJson = JsonSerializer.Serialize(entry, json);
                string indexJson = JsonSerializer.Serialize(new IdempotencyCacheEntry(operation.Id, operation.Fingerprint, entry), json);
                string operationKey = $"{prefix}:operation:{{{operation.Id}}}";
                string idempotencyKey = $"{prefix}:idempotency:{{{operation.Id}}}";
                if (redis is not null)
                {
                    IDatabase database = redis.GetDatabase();
                    await database.StringSetAsync(operationKey, operationJson, TimeSpan.FromMinutes(10));
                    await database.StringSetAsync(idempotencyKey, indexJson, TimeSpan.FromMinutes(10));
                    string nodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(operation.Node))).ToLowerInvariant();
                    await database.SortedSetAddAsync($"{prefix}:operation-index:{nodeHash}", operation.Id, operation.CreatedAt.ToUnixTimeMilliseconds());
                }
                else
                {
                    DistributedCacheEntryOptions expiry = new() { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) };
                    await memory.SetStringAsync(operationKey, operationJson, expiry);
                    await memory.SetStringAsync(idempotencyKey, indexJson, expiry);
                    FieldInfo field = typeof(OperationCache).GetField("_localOperationsByNode", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    ConcurrentDictionary<string, ConcurrentDictionary<string, DateTimeOffset>> indexes = (ConcurrentDictionary<string, ConcurrentDictionary<string, DateTimeOffset>>)field.GetValue(cache)!;
                    indexes[operation.Node][operation.Id] = operation.CreatedAt;
                }
            }

            async Task<ControlOperation> SeedAsync(string node, string key, DateTimeOffset at, string target = "node-a/vm-a", OperationStatus status = OperationStatus.Succeeded, string? owner = null)
            {
                nodes.Add(node);
                OperationReservation reservation = await cache.ReserveAsync(node, "vm.power", key, "hash", default);
                ControlOperation reserved = reservation.Operation!;
                ControlOperation operation = new(reserved.Id, reserved.IdempotencyKey, reserved.Fingerprint, reserved.Type, node, owner ?? instance.Id, at, new("actor-a", "alice", "Alice", "operator"), target: target)
                {
                    Status = status,
                    StartedAt = status == OperationStatus.Queued ? null : at.AddSeconds(1),
                    CompletedAt = status is OperationStatus.Queued or OperationStatus.Running ? null : at.AddSeconds(2),
                };
                await SeedRecordAsync(operation);
                owned.Add(operation);
                return operation;
            }

            List<ControlOperation> ties = [];
            for (int index = 0; index < 9; index++)
            {
                ties.Add(await SeedAsync("node-a", $"tie-{index}", created));
            }

            string[] expected = ties.OrderByDescending(item => item.Id, StringComparer.Ordinal).Select(item => item.Id).ToArray();
            List<string> actual = [];
            OperationPageQuery query = new() { Limit = 2 };
            OperationPage first = await queue.ListPageAsync("NODE-A", query);
            Assert(first.HasMore && first.NextCursor is not null && !first.ScanLimitReached, "A limited page must expose a continuation without claiming the scan budget was reached.");
            actual.AddRange(first.Items.Select(item => item.Id));
            OperationPage page = first;
            while (page.HasMore)
            {
                query.Cursor = page.NextCursor;
                page = await other.ListPageAsync("node-a", query);
                actual.AddRange(page.Items.Select(item => item.Id));
            }

            Assert(actual.SequenceEqual(expected), "All same-millisecond records must appear exactly once in ordinal-descending ID order.");
            Assert(page.NextCursor is null, "The final page must not fabricate a continuation.");
            ControlOperation roundTrip = (await cache.GetAsync(ties[0].Id))!;
            Assert(roundTrip.Actor?.Id == "actor-a" && roundTrip.Target == "node-a/vm-a" && roundTrip.StartedAt == created.AddSeconds(1), "Operation context must round-trip through the cache.");
            using JsonDocument snapshot = JsonDocument.Parse(JsonSerializer.Serialize(OperationCacheEntry.From(roundTrip), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Dictionary<string, JsonElement> oldFields = snapshot.RootElement.EnumerateObject()
                .Where(property => property.Name is not ("actor" or "target" or "startedAt"))
                .ToDictionary(property => property.Name, property => property.Value.Clone());
            ControlOperation old = JsonSerializer.Deserialize<OperationCacheEntry>(JsonSerializer.Serialize(oldFields), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.ToOperation();
            Assert(old.StartedAt is null && old.Actor is null && old.Target == "vm.power:node-a", "Old cache records must remain readable without fabricated actor, target name or start time.");

            IDataProtector cursorProtector = protection.CreateProtector("KvmControl.OperationPage.Cursor.v1");
            using JsonDocument cursorDocument = JsonDocument.Parse(cursorProtector.Unprotect(first.NextCursor!));
            Dictionary<string, JsonElement> cursorFields = cursorDocument.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone());
            cursorFields["expiresAt"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow.AddSeconds(-1));
            string expired = cursorProtector.Protect(JsonSerializer.Serialize(cursorFields));
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 2, Cursor = expired }), 409);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 3, Cursor = first.NextCursor }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-b", new() { Limit = 2, Cursor = first.NextCursor }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 2, Target = "other", Cursor = first.NextCursor }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 2, Cursor = first.NextCursor![..^8] + "invalid!" }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Cursor = new string('x', 4097) }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 101 }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Status = (OperationStatus)999 }), 400);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { From = created.AddSeconds(1), To = created }), 400);

            OperationPage exact = await queue.ListPageAsync("node-a", new() { ActorId = "actor-a", Type = "vm.power", Target = "node-a/vm-a", Status = OperationStatus.Succeeded, From = created, To = created });
            Assert(exact.Items.Count == ties.Count && !exact.HasMore, "Exact filters and inclusive creation-time endpoints must be applied together.");
            Assert((await queue.ListPageAsync("node-a", new() { ActorId = "ACTOR-A" })).Items.Count == 0, "Actor ID filtering must be exact, not case-insensitive.");
            Assert((await queue.ListPageAsync("node-a", new() { Target = "node-a/vm" })).Items.Count == 0, "Target filtering must not be a substring search.");

            ControlOperation inserted = await SeedAsync("node-a", "inserted-newer", created.AddMilliseconds(1));
            OperationPage continuation = await cache.ListPageAsync("node-a", new() { Limit = 2, Cursor = first.NextCursor });
            Assert(continuation.Items.All(item => item.Id != inserted.Id) && continuation.Items[0].Id == expected[2], "A newer insertion must not shift or restart an existing continuation.");
            ControlOperation boundary = ties.Single(item => item.Id == first.Items[^1].Id);
            await cache.ReleaseAsync(boundary);
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 2, Cursor = first.NextCursor }), 409);

            OperationPage changedAnchor = await cache.ListPageAsync("node-a", new() { Limit = 2 });
            ControlOperation changed = owned.Single(item => item.Id == changedAnchor.Items[^1].Id);
            ControlOperation rescored = new(changed.Id, changed.IdempotencyKey, changed.Fingerprint, changed.Type, changed.Node, changed.OwnerId, changed.CreatedAt.AddMilliseconds(20), changed.Actor, target: changed.Target)
            {
                Status = changed.Status,
                CompletedAt = changed.CompletedAt,
            };
            await SeedRecordAsync(rescored);
            owned[owned.IndexOf(changed)] = rescored;
            await ExpectPageErrorAsync(() => cache.ListPageAsync("node-a", new() { Limit = 2, Cursor = changedAnchor.NextCursor }), 409);
            Console.WriteLine($"PASS operations {backend}: context, tied scores, opaque query-bound cursors, exact filters, insertion and changed/missing anchors");

            for (int index = 0; index < 405; index++)
            {
                await SeedAsync("sparse", $"sparse-{index}", created.AddMilliseconds(index), target: "not-selected");
            }

            OperationPage sparse = await queue.ListPageAsync("sparse", new() { Target = "selected" });
            Assert(sparse.Items.Count == 0 && sparse.HasMore && sparse.ScanLimitReached && sparse.NextCursor is not null, "Four hundred nonmatching candidates must return an empty but continuable page.");
            OperationPage sparseTail = await queue.ListPageAsync("sparse", new() { Target = "selected", Cursor = sparse.NextCursor });
            Assert(sparseTail.Items.Count == 0 && !sparseTail.HasMore && !sparseTail.ScanLimitReached, "Sparse empty continuation must advance by last scanned, not last matched.");

            List<ControlOperation> stale = [];
            for (int index = 0; index < 401; index++)
            {
                stale.Add(await SeedAsync("stale", $"stale-{index}", created.AddMilliseconds(index)));
            }

            foreach (ControlOperation operation in stale)
            {
                if (redis is null)
                {
                    await memory.RemoveAsync($"{prefix}:operation:{{{operation.Id}}}");
                }
                else
                {
                    await redis.GetDatabase().KeyDeleteAsync($"{prefix}:operation:{{{operation.Id}}}");
                }
            }

            // The 400th stale member must survive this response because it anchors the continuation.
            await SeedAsync("stale", "stale-live", created.AddMilliseconds(-1));
            OperationPage staleFirst = await queue.ListPageAsync("stale", new() { Limit = 1 });
            Assert(staleFirst.Items.Count == 0 && staleFirst.HasMore && staleFirst.ScanLimitReached, "Expired values still consume the bounded candidate budget.");
            OperationPage staleTail = await queue.ListPageAsync("stale", new() { Limit = 1, Cursor = staleFirst.NextCursor });
            Assert(staleTail.Items.Count == 1 && staleTail.Items[0].Id == owned[^1].Id && !staleTail.HasMore, "The stale boundary anchor must not be pruned by the response that returned it.");
            Console.WriteLine($"PASS operations {backend}: bounded sparse filtering and expired cache values");

            if (redis is not null)
            {
                string missingOwner = $"missing-{Guid.NewGuid():N}";
                ControlOperation orphan = await SeedAsync("orphan", "orphan", created, status: OperationStatus.Running, owner: missingOwner);
                Assert(await queue.GetAsync(orphan.Id, default, "other-node") is null && (await cache.GetAsync(orphan.Id))?.Status == OperationStatus.Running, "A foreign route node must not trigger owner-loss mutation before its 404.");
                OperationPage normalized = await queue.ListPageAsync("orphan", new() { Status = OperationStatus.Aborted });
                Assert(normalized.Items.Count == 1 && normalized.Items[0].Id == orphan.Id && normalized.Items[0].Status == OperationStatus.Aborted, "Owner-loss normalization must run before the page's status filter.");
                Assert((await queue.GetAsync(orphan.Id, default))?.Status == OperationStatus.Aborted, "Detail reads and filtered lists must share owner-loss normalization.");
                Console.WriteLine("PASS operations Redis: owner-loss normalization precedes status filtering");
            }
        }
        finally
        {
            foreach (ControlOperation operation in owned)
            {
                await cache.ReleaseAsync(operation);
            }

            if (redis is not null)
            {
                RedisKey[] indexKeys = nodes.Select(node => (RedisKey)$"{prefix}:operation-index:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node))).ToLowerInvariant()}").ToArray();
                if (indexKeys.Length > 0)
                {
                    await redis.GetDatabase().KeyDeleteAsync(indexKeys);
                }
            }
        }
    }

    private static async Task VerifyExecutionFailsClosedAsync()
    {
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationCache cache = new(memory, Options.Create(new CacheOptions { InstanceName = $"OperationDeny-{Guid.NewGuid():N}" }), new ControlInstance());
        IOptions<OperationOptions> options = Options.Create(new OperationOptions { WorkerCount = 1 });
        OperationQueue queue = new(cache, options);
        bool called = false;
        OperationReservation missingActor = await queue.EnqueueAsync(
            "no-actor",
            "hash",
            "vm.power",
            "node",
            _ =>
            {
                called = true;
                return Task.FromResult<object?>(null);
            },
            default);
        using OperationWorker worker = new(queue, options, NullLogger<OperationWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            ControlOperation operation = missingActor.Operation!;
            await operation.Completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(!called && operation.Status == OperationStatus.Failed && operation.GrpcStatusCode == StatusCode.PermissionDenied.ToString(), "Missing actor and authorization service must never execute host work.");
            Assert(operation.StartedAt is not null && operation.CompletedAt >= operation.StartedAt, "StartedAt must describe worker processing even when admission denies host work.");
        }
        finally
        {
            await worker.StopAsync(default);
        }

        ControlOperation unknown = new("unknown", "key", "hash", "vm.unrecognized", "node", "owner", actor: new("actor", "name", "Name", "administrator"));
        try
        {
            await queue.PrepareExecutionAsync(unknown);
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.PermissionDenied)
        {
            Console.WriteLine("PASS operations: missing actor/authorization and unknown operation types fail closed; StartedAt is worker processing");
            return;
        }

        throw new InvalidOperationException("An unknown operation type must not pass execution authorization.");
    }

    private static async Task ExpectPageErrorAsync(Func<Task<OperationPage>> action, int status)
    {
        try
        {
            await action();
        }
        catch (OperationPageException exception) when (exception.HttpStatusCode == status)
        {
            return;
        }

        throw new InvalidOperationException($"Expected operation page error HTTP {status}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

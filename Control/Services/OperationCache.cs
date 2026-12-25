using Control.Model;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Control.Services;

// Redis reservations are atomic across instances; without Redis, locking is process-local only.
public sealed class OperationCache(
    IDistributedCache cache,
    IOptions<Model.Options.CacheOptions> options,
    ControlInstance instance,
    IConnectionMultiplexer? redis = null,
    IDataProtectionProvider? dataProtectionProvider = null)
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private const int _pageCandidateBudget = 400;
    private readonly IDataProtector _cursorProtector = (dataProtectionProvider ?? new EphemeralDataProtectionProvider()).CreateProtector("KvmControl.OperationPage.Cursor.v1");
    private readonly SemaphoreSlim _localLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, DateTimeOffset>> _localOperationsByNode = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _retention = TimeSpan.FromHours(Math.Clamp(options.Value.OperationRetentionHours, 168, 720));
    private readonly string _prefix = $"{options.Value.InstanceName}:";

    // Scope keys by lowercased node and operation type; a different request fingerprint is a conflict.
    public async Task<OperationReservation?> LookupAsync(
        string node,
        string type,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        string normalizedNode = node.ToLowerInvariant();
        string reservationHash = CreateReservationHash(normalizedNode, type, idempotencyKey);
        string? json;
        if (redis is not null)
        {
            RedisValue value = await redis.GetDatabase().StringGetAsync(IdempotencyKey(reservationHash));
            json = value.IsNull ? null : value.ToString();
        }
        else
        {
            json = await cache.GetStringAsync(IdempotencyKey(reservationHash), cancellationToken);
        }

        if (json is null)
        {
            return null;
        }

        IdempotencyCacheEntry existing = DeserializeIndex(json);
        if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return new OperationReservation(OperationEnqueueResult.Conflict, null);
        }

        ControlOperation operation = await GetAsync(existing.OperationId, cancellationToken) ?? existing.Operation.ToOperation();
        return new OperationReservation(OperationEnqueueResult.Existing, operation);
    }

    public async Task<OperationReservation> ReserveAsync(
        string node,
        string type,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken,
        OperationActorMetadata? actor = null,
        string? correlationId = null,
        string? target = null)
    {
        string normalizedNode = node.ToLowerInvariant();
        string reservationHash = CreateReservationHash(normalizedNode, type, idempotencyKey);
        ControlOperation candidate = new(reservationHash, idempotencyKey, fingerprint, type, normalizedNode, instance.Id, actor: actor, correlationId: correlationId, target: target);
        OperationCacheEntry operationEntry = OperationCacheEntry.From(candidate);
        IdempotencyCacheEntry indexEntry = new(candidate.Id, fingerprint, operationEntry);
        string operationJson = JsonSerializer.Serialize(operationEntry, _jsonOptions);
        string indexJson = JsonSerializer.Serialize(indexEntry, _jsonOptions);
        string indexKey = IdempotencyKey(reservationHash);
        string operationKey = OperationKey(reservationHash);

        if (redis is not null)
        {
            IDatabase database = redis.GetDatabase();
            RedisResult result = await database.ScriptEvaluateAsync(
                "local current=redis.call('GET',KEYS[1]); if current then return {0,current} end; redis.call('SET',KEYS[2],ARGV[1],'PX',ARGV[3]); redis.call('SET',KEYS[1],ARGV[2],'PX',ARGV[3]); return {1,ARGV[2]}",
                [indexKey, operationKey],
                [operationJson, indexJson, ((long)_retention.TotalMilliseconds).ToString()]);

            // IDs are deterministic; only the atomic script can identify the caller that won the reservation.
            RedisResult[] reservation = (RedisResult[])result!;
            bool created = (long)reservation[0] == 1;
            IdempotencyCacheEntry reserved = DeserializeIndex((string)reservation[1]!);
            if (!string.Equals(reserved.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                return new OperationReservation(OperationEnqueueResult.Conflict, null);
            }

            ControlOperation operation = await GetAsync(reserved.OperationId, cancellationToken) ?? reserved.Operation.ToOperation();
            if (created)
            {
                await AddToIndexAsync(operation);
            }

            return new OperationReservation(
                created
                    ? OperationEnqueueResult.Created
                    : OperationEnqueueResult.Existing,
                operation);
        }

        await _localLock.WaitAsync(cancellationToken);
        try
        {
            string? cachedIndex = await cache.GetStringAsync(indexKey, cancellationToken);
            if (cachedIndex is not null)
            {
                IdempotencyCacheEntry existing = DeserializeIndex(cachedIndex);
                if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return new OperationReservation(OperationEnqueueResult.Conflict, null);
                }

                ControlOperation operation = await GetAsync(existing.OperationId, cancellationToken) ?? existing.Operation.ToOperation();
                return new OperationReservation(OperationEnqueueResult.Existing, operation);
            }

            DistributedCacheEntryOptions cacheOptions = CacheOptions();
            await cache.SetStringAsync(operationKey, operationJson, cacheOptions, cancellationToken);
            await cache.SetStringAsync(indexKey, indexJson, cacheOptions, cancellationToken);
            await AddToIndexAsync(candidate);
            return new OperationReservation(OperationEnqueueResult.Created, candidate);
        }
        finally
        {
            _localLock.Release();
        }
    }

    // Fence writes by execution incarnation as well as the deterministic operation ID.
    public async Task SetAsync(ControlOperation operation, CancellationToken cancellationToken = default)
    {
        await WriteAsync(operation, null, 0, cancellationToken);
    }

    internal Task<OperationStateChange> TransitionAsync(ControlOperation operation, OperationStatus expected, int ownerLease, CancellationToken cancellationToken = default)
    {
        return WriteAsync(operation, expected, ownerLease, cancellationToken);
    }

    private async Task<OperationStateChange> WriteAsync(ControlOperation operation, OperationStatus? expected, int ownerLease, CancellationToken cancellationToken)
    {
        OperationCacheEntry entry;
        lock (operation)
        {
            entry = OperationCacheEntry.From(operation);
        }

        string operationJson = JsonSerializer.Serialize(entry, _jsonOptions);
        string indexJson = JsonSerializer.Serialize(new IdempotencyCacheEntry(entry.Id, entry.Fingerprint, entry), _jsonOptions);
        string indexKey = IdempotencyKey(entry.Id);
        string operationKey = OperationKey(entry.Id);
        cancellationToken.ThrowIfCancellationRequested();
        if (redis is not null)
        {
            // Lease checks and state changes must be one decision. Owner keys require non-cluster Redis.
            RedisResult result = await redis.GetDatabase().ScriptEvaluateAsync(
                """
                local current=redis.call('GET',KEYS[2]);
                local index=redis.call('GET',KEYS[1]);
                if not current or not index then return {0,current or ''} end;
                local old=cjson.decode(current);
                local new=cjson.decode(ARGV[1]);
                local reserved=cjson.decode(index);
                if reserved.operationId~=new.id or old.ownerId~=new.ownerId or old.createdAt~=new.createdAt then return {0,current} end;
                if old.status==tonumber(ARGV[5]) or (old.status==tonumber(ARGV[6]) and new.status~=old.status) then return {0,current} end;
                if ARGV[4]~='' and old.status~=tonumber(ARGV[4]) then return {0,current} end;
                local mode=tonumber(ARGV[7]);
                if mode~=0 then
                    local alive=redis.call('EXISTS',KEYS[3]);
                    if (mode==1 and alive==0) or (mode==-1 and alive==1) then return {0,current} end;
                end;
                redis.call('SET',KEYS[2],ARGV[1],'PX',ARGV[3]);
                redis.call('SET',KEYS[1],ARGV[2],'PX',ARGV[3]);
                return {1,ARGV[1]}
                """,
                [indexKey, operationKey, OwnerKey(entry.OwnerId)],
                [operationJson, indexJson, (long)_retention.TotalMilliseconds,
                    expected is null ? string.Empty : ((int)expected.Value).ToString(CultureInfo.InvariantCulture),
                    (int)OperationStatus.Cancelled, (int)OperationStatus.Aborted, ownerLease]);
            RedisResult[] values = (RedisResult[])result!;
            string current = (string)values[1]!;
            if ((long)values[0] == 1)
            {
                await AddToIndexAsync(operation);
            }

            return new OperationStateChange((long)values[0] == 1, current.Length == 0 ? null : JsonSerializer.Deserialize<OperationCacheEntry>(current, _jsonOptions)!.ToOperation());
        }

        await _localLock.WaitAsync(cancellationToken);
        try
        {
            ControlOperation? current = await GetAsync(entry.Id, cancellationToken);
            string? index = await cache.GetStringAsync(indexKey, cancellationToken);
            if (current is null || index is null || DeserializeIndex(index).OperationId != entry.Id
                || current.OwnerId != entry.OwnerId || current.CreatedAt != entry.CreatedAt
                || current.Status == OperationStatus.Cancelled
                || (current.Status == OperationStatus.Aborted && entry.Status != OperationStatus.Aborted)
                || (expected is not null && current.Status != expected))
            {
                return new OperationStateChange(false, current);
            }

            // No cancellation between these two in-memory writes while the singleton lock is held.
            await cache.SetStringAsync(operationKey, operationJson, CacheOptions(), CancellationToken.None);
            await cache.SetStringAsync(indexKey, indexJson, CacheOptions(), CancellationToken.None);
            return new OperationStateChange(true, entry.ToOperation());
        }
        finally
        {
            _localLock.Release();
        }
    }

    internal bool Owns(ControlOperation operation)
    {
        return operation.OwnerId == instance.Id;
    }

    internal async Task<bool> HasOwnerLeaseAsync(string ownerId)
    {
        return redis is null || await redis.GetDatabase().KeyExistsAsync(OwnerKey(ownerId));
    }

    // Newest first with an exclusive before cursor; remove expired records from the index.
    public async Task<IReadOnlyList<ControlOperation>> ListAsync(
        string node,
        int limit,
        DateTimeOffset? before,
        CancellationToken cancellationToken = default)
    {
        string normalizedNode = node.ToLowerInvariant();
        int effectiveLimit = Math.Clamp(limit, 1, 100);
        if (redis is not null)
        {
            IDatabase database = redis.GetDatabase();
            double maximumScore = before?.ToUnixTimeMilliseconds() ?? double.PositiveInfinity;
            RedisValue[] ids = await database.SortedSetRangeByScoreAsync(
                OperationIndexKey(normalizedNode),
                stop: maximumScore,
                exclude: before is null ? Exclude.None : Exclude.Stop,
                order: Order.Descending,
                take: Math.Min(effectiveLimit * 4, 400));
            List<ControlOperation> operations = [];
            List<RedisValue> stale = [];
            foreach (RedisValue id in ids)
            {
                ControlOperation? operation = await GetAsync(id.ToString(), cancellationToken);
                if (operation is null)
                {
                    stale.Add(id);
                    continue;
                }

                operations.Add(operation);
                if (operations.Count == effectiveLimit)
                {
                    break;
                }
            }

            if (stale.Count > 0)
            {
                await database.SortedSetRemoveAsync(OperationIndexKey(normalizedNode), stale.ToArray());
            }

            return operations;
        }

        if (!_localOperationsByNode.TryGetValue(normalizedNode, out ConcurrentDictionary<string, DateTimeOffset>? index))
        {
            return [];
        }

        List<ControlOperation> local = [];
        foreach ((string id, DateTimeOffset createdAt) in index
                     .Where(item => before is null || item.Value < before.Value)
                     .OrderByDescending(item => item.Value.ToUnixTimeMilliseconds())
                     .ThenByDescending(item => item.Key, StringComparer.Ordinal)
                     .Take(effectiveLimit * 4))
        {
            ControlOperation? operation = await GetAsync(id, cancellationToken);
            if (operation is null)
            {
                index.TryRemove(id, out _);
                continue;
            }

            local.Add(operation);
            if (local.Count == effectiveLimit)
            {
                break;
            }
        }

        return local;
    }

    // The cursor advances by the last candidate inspected, including expired and nonmatching records.
    public async Task<OperationPage> ListPageAsync(
        string node,
        OperationPageQuery query,
        CancellationToken cancellationToken = default,
        Func<ControlOperation, Task>? observe = null,
        Func<IReadOnlyList<ControlOperation>, Task>? authorize = null,
        Func<ControlOperation, bool>? visible = null)
    {
        ValidatePageQuery(query);
        string normalizedNode = node.ToLowerInvariant();
        string binding = PageBinding(normalizedNode, query);
        OperationPageCursor? cursor = ReadCursor(query.Cursor, binding);
        OperationCandidateBatch candidateBatch = await ReadCandidatesAsync(normalizedNode, cursor);
        List<OperationPageCandidate> candidates = candidateBatch.Candidates;
        bool moreCandidates = candidateBatch.HasMore;
        List<ControlOperation> operations = [];
        OperationPageCandidate? lastScanned = null;
        int scanned = 0;
        foreach (OperationPageCandidate[] batch in candidates.Chunk(Math.Clamp(query.Limit, 16, 50)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ControlOperation?[] records = await Task.WhenAll(batch.Select(candidate => GetAsync(candidate.Id, cancellationToken)));
            if (authorize is not null)
            {
                await authorize(records.OfType<ControlOperation>().ToArray());
            }

            for (int index = 0; index < batch.Length && operations.Count < query.Limit; index++)
            {
                lastScanned = batch[index];
                scanned++;
                ControlOperation? operation = records[index];
                if (operation is null || operation.Node != normalizedNode || visible?.Invoke(operation) == false)
                {
                    continue;
                }

                if (observe is not null)
                {
                    await observe(operation);
                }

                if (Matches(operation, query))
                {
                    operations.Add(operation);
                }
            }

            if (operations.Count == query.Limit)
            {
                break;
            }
        }

        bool hasMore = scanned < candidates.Count || moreCandidates;
        string? nextCursor = hasMore && lastScanned is not null
            ? _cursorProtector.Protect(JsonSerializer.Serialize(new OperationPageCursor(binding, lastScanned.Id, lastScanned.Score, DateTimeOffset.UtcNow.AddHours(1)), _jsonOptions))
            : null;

        // Do not prune stale members here: the last scanned member can be the next page's anchor.
        return new OperationPage(operations, hasMore, nextCursor, scanned == _pageCandidateBudget && hasMore);
    }

    private async Task<OperationCandidateBatch> ReadCandidatesAsync(string node, OperationPageCursor? cursor)
    {
        if (redis is not null)
        {
            RedisResult result = await redis.GetDatabase().ScriptEvaluateAsync(
                "local start=0; if ARGV[1]~='' then local score=redis.call('ZSCORE',KEYS[1],ARGV[1]); if not score or tonumber(score)~=tonumber(ARGV[2]) then return {-1} end; start=redis.call('ZREVRANK',KEYS[1],ARGV[1])+1 end; local entries=redis.call('ZREVRANGE',KEYS[1],start,start+tonumber(ARGV[3])-1,'WITHSCORES'); local more=0; if start+(#entries/2)<redis.call('ZCARD',KEYS[1]) then more=1 end; return {0,more,entries}",
                [OperationIndexKey(node)],
                [cursor?.Member ?? string.Empty, cursor?.Score.ToString(CultureInfo.InvariantCulture) ?? string.Empty, _pageCandidateBudget]);
            RedisResult[] values = (RedisResult[])result!;
            if ((long)values[0] == -1)
            {
                throw new OperationPageException("The operation page anchor has expired or changed. Reload the list.", true);
            }

            RedisResult[] entries = (RedisResult[])values[2]!;
            List<OperationPageCandidate> candidates = [];
            for (int index = 0; index < entries.Length; index += 2)
            {
                candidates.Add(new OperationPageCandidate((string)entries[index]!, (long)entries[index + 1]));
            }

            return new OperationCandidateBatch(candidates, (long)values[1] == 1);
        }

        // Snapshot only the index, not mutable operation state; compare integer milliseconds like Redis.
        KeyValuePair<string, DateTimeOffset>[] snapshot = _localOperationsByNode.TryGetValue(node, out ConcurrentDictionary<string, DateTimeOffset>? local)
            ? local.ToArray()
            : [];
        if (cursor is not null && !snapshot.Any(item => string.Equals(item.Key, cursor.Member, StringComparison.Ordinal) && item.Value.ToUnixTimeMilliseconds() == cursor.Score))
        {
            throw new OperationPageException("The operation page anchor has expired or changed. Reload the list.", true);
        }

        List<OperationPageCandidate> ordered = snapshot
            .Where(item => cursor is null || item.Value.ToUnixTimeMilliseconds() < cursor.Score
                || (item.Value.ToUnixTimeMilliseconds() == cursor.Score && string.CompareOrdinal(item.Key, cursor.Member) < 0))
            .OrderByDescending(item => item.Value.ToUnixTimeMilliseconds())
            .ThenByDescending(item => item.Key, StringComparer.Ordinal)
            .Take(_pageCandidateBudget + 1)
            .Select(item => new OperationPageCandidate(item.Key, item.Value.ToUnixTimeMilliseconds()))
            .ToList();
        bool hasMore = ordered.Count > _pageCandidateBudget;
        if (hasMore)
        {
            ordered.RemoveAt(_pageCandidateBudget);
        }

        return new OperationCandidateBatch(ordered, hasMore);
    }

    private static void ValidatePageQuery(OperationPageQuery query)
    {
        if (query.Limit is < 1 or > 100 || query.Type?.Length > 128 || query.ActorId?.Length > 128 || query.Target?.Length > 256
            || query.Cursor?.Length > 4096 || (query.Status is { } status && !Enum.IsDefined(status))
            || (query.From is { } from && query.To is { } to && from > to))
        {
            throw new OperationPageException("Invalid operation page filters.");
        }
    }

    private static string PageBinding(string node, OperationPageQuery query)
    {
        // Limit is deliberately bound too: a continuation belongs to exactly one query and order.
        string filters = JsonSerializer.Serialize(
            new OperationCursorFilterPayload(
                node,
                query.Limit,
                query.Type,
                query.Status,
                query.ActorId,
                query.Target,
                query.From?.UtcTicks,
                query.To?.UtcTicks,
                "createdAtMs:desc,member:ordinal-desc"),
            _jsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filters)));
    }

    private sealed record OperationCandidateBatch(List<OperationPageCandidate> Candidates, bool HasMore);

    private sealed record OperationCursorFilterPayload(
        string Node,
        int Limit,
        string? Type,
        OperationStatus? Status,
        string? ActorId,
        string? Target,
        long? From,
        long? To,
        string Order);

    private OperationPageCursor? ReadCursor(string? value, string binding)
    {
        if (value is null)
        {
            return null;
        }

        OperationPageCursor cursor;
        try
        {
            cursor = JsonSerializer.Deserialize<OperationPageCursor>(_cursorProtector.Unprotect(value), _jsonOptions)
                ?? throw new JsonException();
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            throw new OperationPageException("Invalid operation page cursor.");
        }

        if (!string.Equals(cursor.Binding, binding, StringComparison.Ordinal) || string.IsNullOrEmpty(cursor.Member) || cursor.Member.Length > 128)
        {
            throw new OperationPageException("The operation page cursor does not match these filters.");
        }

        if (cursor.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new OperationPageException("The operation page cursor has expired. Reload the list.", true);
        }

        return cursor;
    }

    private static bool Matches(ControlOperation operation, OperationPageQuery query)
    {
        return (query.Type is null || string.Equals(operation.Type, query.Type, StringComparison.Ordinal))
            && (query.Status is null || operation.Status == query.Status)
            && (query.ActorId is null || string.Equals(operation.Actor?.Id, query.ActorId, StringComparison.Ordinal))
            && (query.Target is null || string.Equals(operation.Target, query.Target, StringComparison.Ordinal))
            && (query.From is null || operation.CreatedAt >= query.From)
            && (query.To is null || operation.CreatedAt <= query.To);
    }

    private sealed record OperationPageCursor(string Binding, string Member, long Score, DateTimeOffset ExpiresAt);

    private sealed record OperationPageCandidate(string Id, long Score);

    public async Task<ControlOperation?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        string? json;
        if (redis is not null)
        {
            RedisValue value = await redis.GetDatabase().StringGetAsync(OperationKey(id));
            json = value.IsNull ? null : value.ToString();
        }
        else
        {
            json = await cache.GetStringAsync(OperationKey(id), cancellationToken);
        }

        ControlOperation? operation = json is null ? null : JsonSerializer.Deserialize<OperationCacheEntry>(json, _jsonOptions)?.ToOperation();
        if (operation?.CompletedAt is not null)
        {
            operation.Completion.TrySetResult();
        }

        return operation;
    }

    // Local ownership is always alive; without Redis, remote ownership cannot be checked and is treated as alive.
    public async Task<bool> IsOwnerAliveAsync(string ownerId)
    {
        if (string.Equals(ownerId, instance.Id, StringComparison.Ordinal))
        {
            return true;
        }

        if (redis is null)
        {
            return true;
        }

        return await redis.GetDatabase().KeyExistsAsync(OwnerKey(ownerId));
    }

    // Renew the 30-second Redis owner lease; no-op without Redis.
    public async Task RefreshOwnerAsync()
    {
        if (redis is not null)
        {
            await redis.GetDatabase().StringSetAsync(OwnerKey(instance.Id), "1", TimeSpan.FromSeconds(30));
        }
    }

    // Roll back the reservation and cached operation when enqueueing fails.
    public async Task ReleaseAsync(ControlOperation operation, CancellationToken cancellationToken = default)
    {
        string reservationHash = CreateReservationHash(operation.Node.ToLowerInvariant(), operation.Type, operation.IdempotencyKey);
        string indexKey = IdempotencyKey(reservationHash);
        string operationKey = OperationKey(reservationHash);
        if (redis is not null)
        {
            RedisResult result = await redis.GetDatabase().ScriptEvaluateAsync(
                "local current=redis.call('GET',KEYS[1]); if current then local item=cjson.decode(current); local old=item.operation; local expected=cjson.decode(ARGV[2]); if item.operationId==ARGV[1] and old.ownerId==expected.ownerId and old.createdAt==expected.createdAt and old.status~=tonumber(ARGV[3]) then redis.call('DEL',KEYS[1]); redis.call('DEL',KEYS[2]); return 1 end end; return 0",
                [indexKey, operationKey],
                [operation.Id, JsonSerializer.Serialize(OperationCacheEntry.From(operation), _jsonOptions), (int)OperationStatus.Cancelled]);
            if ((long)result == 1)
            {
                await RemoveFromIndexAsync(operation);
            }

            return;
        }

        await _localLock.WaitAsync(cancellationToken);
        try
        {
            ControlOperation? current = await GetAsync(operation.Id, cancellationToken);
            if (current is null || current.OwnerId != operation.OwnerId || current.CreatedAt != operation.CreatedAt || current.Status == OperationStatus.Cancelled)
            {
                return;
            }

            await cache.RemoveAsync(indexKey, cancellationToken);
            await cache.RemoveAsync(operationKey, cancellationToken);
            await RemoveFromIndexAsync(operation);
        }
        finally
        {
            _localLock.Release();
        }
    }

    private async Task AddToIndexAsync(ControlOperation operation)
    {
        string normalizedNode = operation.Node.ToLowerInvariant();
        if (redis is not null)
        {
            IDatabase database = redis.GetDatabase();
            string key = OperationIndexKey(normalizedNode);
            await database.SortedSetAddAsync(key, operation.Id, operation.CreatedAt.ToUnixTimeMilliseconds());
            await database.KeyExpireAsync(key, _retention);
            return;
        }

        ConcurrentDictionary<string, DateTimeOffset> index = _localOperationsByNode.GetOrAdd(
            normalizedNode,
            _ => new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        index[operation.Id] = operation.CreatedAt;
    }

    private async Task RemoveFromIndexAsync(ControlOperation operation)
    {
        string normalizedNode = operation.Node.ToLowerInvariant();
        if (redis is not null)
        {
            await redis.GetDatabase().SortedSetRemoveAsync(OperationIndexKey(normalizedNode), operation.Id);
            return;
        }

        if (_localOperationsByNode.TryGetValue(normalizedNode, out ConcurrentDictionary<string, DateTimeOffset>? index))
        {
            index.TryRemove(operation.Id, out _);
            if (index.IsEmpty)
            {
                _localOperationsByNode.TryRemove(new KeyValuePair<string, ConcurrentDictionary<string, DateTimeOffset>>(normalizedNode, index));
            }
        }
    }

    private DistributedCacheEntryOptions CacheOptions()
    {
        return new() { AbsoluteExpirationRelativeToNow = _retention };
    }

    private string OperationKey(string reservationHash)
    {
        return $"{_prefix}operation:{{{reservationHash}}}";
    }

    private string IdempotencyKey(string reservationHash)
    {
        return $"{_prefix}idempotency:{{{reservationHash}}}";
    }

    private string OperationIndexKey(string node)
    {
        return $"{_prefix}operation-index:{CreateNodeHash(node)}";
    }

    private string OwnerKey(string ownerId)
    {
        return $"{_prefix}owner:{ownerId}";
    }

    private static string CreateNodeHash(string node)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node))).ToLowerInvariant();
    }

    internal static string CreateReservationHash(string node, string type, string key)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{node}\n{type}\n{key}"))).ToLowerInvariant();
    }

    private static IdempotencyCacheEntry DeserializeIndex(string json)
    {
        return JsonSerializer.Deserialize<IdempotencyCacheEntry>(json, _jsonOptions)!;
    }
}

using Control.Data.Context;
using Control.Data.Entity;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Control.Ipam;

public sealed partial class IpamStore
{
    public async Task<IpamPage<IpamPool>> PoolsAsync(AdminActor actor, string? node = null, string? after = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        if (!current.Can("ipam.read"))
        {
            throw Forbidden();
        }

        ValidatePage(after, limit);
        await using ControlDbContext context = database.CreateContext();
        IQueryable<IpamPoolRow> query = context.IpamPools.AsNoTracking().Where(pool => pool.Id.CompareTo(after ?? string.Empty) > 0);
        if (!current.AllIpPools)
        {
            string[] poolIds = current.IpPoolIds.ToArray();
            query = query.Where(pool => poolIds.Contains(pool.Id));
        }

        if (!current.AllNodes || node is not null)
        {
            string[] nodeNames = (node is null ? current.Nodes : current.AllNodes ? [node] : current.Nodes.Where(value => value.Equals(node, StringComparison.OrdinalIgnoreCase)))
                .Select(value => value.ToLowerInvariant())
                .ToArray();
            query = query.Where(pool => context.IpamPoolNodes.Any(poolNode => poolNode.PoolId == pool.Id
                && context.Nodes.Any(candidate => candidate.Id == poolNode.NodeId && nodeNames.Contains(candidate.Name.ToLower()))));
        }

        List<string> ids = await query.OrderBy(pool => pool.Id).Select(pool => pool.Id).Take(limit + 1).ToListAsync(cancellationToken);
        bool more = ids.Count > limit;
        List<IpamPool> result = [];
        foreach (string id in ids.Take(limit))
        {
            IpamPool? pool = await ReadPoolAsync(context, id, cancellationToken);
            if (pool is not null)
            {
                result.Add(VisiblePool(pool, current, node));
            }
        }

        return new IpamPage<IpamPool>(result, more ? ids[limit - 1] : null);
    }

    public async Task<IpamPool> PoolAsync(string id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        IpamPool pool = await ReadPoolAsync(context, Id(id), cancellationToken) ?? throw Missing();
        EnsurePoolRead(pool, current);
        return VisiblePool(pool, current, null);
    }

    public async Task<IpamPage<IpamAddress>> AddressesAsync(string poolId, AdminActor actor, string? after = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        IpamPool pool = await PoolAsync(poolId, current, cancellationToken);
        ValidatePage(after, limit);
        await using ControlDbContext context = database.CreateContext();
        IQueryable<IpamAddressRow> query = context.IpamAddresses.AsNoTracking()
            .Where(address => address.PoolId == poolId && address.Id.CompareTo(after ?? string.Empty) > 0);
        if (!current.AllNodes)
        {
            string[] nodes = current.Nodes.Select(value => value.ToLowerInvariant()).ToArray();
            query = query.Where(address => address.BindingId == null || context.IpamBindings.Any(binding => binding.Id == address.BindingId
                && context.CreationIntents.Any(intent => intent.Id == binding.IntentId && nodes.Contains(intent.NodeName.ToLower()))));
        }

        List<IpamAddressRow> rows = await query.OrderBy(address => address.Id).Take(limit + 1).ToListAsync(cancellationToken);
        string[] bindingIds = rows.Where(address => address.BindingId is not null).Select(address => address.BindingId!).Distinct().ToArray();
        Dictionary<string, string> states = bindingIds.Length == 0
            ? new Dictionary<string, string>()
            : await context.IpamBindings.AsNoTracking().Where(binding => bindingIds.Contains(binding.Id))
                .ToDictionaryAsync(binding => binding.Id, binding => binding.State, cancellationToken);
        List<IpamAddress> result = rows.Select(address => new IpamAddress(
            address.Id,
            address.PoolId,
            address.Address,
            address.BindingId is null ? (pool.Enabled ? "available" : "unavailable") : states.GetValueOrDefault(address.BindingId, "quarantined"),
            address.BindingId,
            address.Revision)).ToList();
        return Page(result, limit, item => item.Id);
    }

    public async Task<IpamPage<IpamBinding>> BindingsAsync(string poolId, AdminActor actor, string? after = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        await PoolAsync(poolId, current, cancellationToken);
        ValidatePage(after, limit);
        await using ControlDbContext context = database.CreateContext();
        IQueryable<IpamBindingRow> query = context.IpamBindings.AsNoTracking()
            .Where(binding => binding.PoolId == poolId && binding.Id.CompareTo(after ?? string.Empty) > 0);
        if (!current.AllNodes)
        {
            string[] nodes = current.Nodes.Select(value => value.ToLowerInvariant()).ToArray();
            query = query.Where(binding => context.CreationIntents.Any(intent => intent.Id == binding.IntentId && nodes.Contains(intent.NodeName.ToLower())));
        }

        List<IpamBinding> rows = await BindingQuery(context, query).Take(limit + 1).ToListAsync(cancellationToken);
        return Page(rows, limit, item => item.Id);
    }

    public async Task<IpamBinding> BindingAsync(string bindingId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        IpamBinding binding = await BindingByIdAsync(context, Id(bindingId), cancellationToken) ?? throw Missing();
        if (!current.CanIpPool("ipam.read", binding.PoolId, binding.NodeName))
        {
            throw Forbidden();
        }

        return binding;
    }

    // Coordinator-only durable reads, not directly returned by a controller.
    public async Task<IpamCreationIntent?> GetIntentAsync(string intentId, CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        return await ReadIntentAsync(context, Id(intentId), cancellationToken);
    }

    public async Task<IpamCreationIntent> GetIntentAsync(string intentId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        IpamCreationIntent intent = await GetIntentAsync(intentId, cancellationToken) ?? throw Missing();
        EnsureIntentRead(intent, current);
        return intent;
    }

    public async Task<IpamCreationIntent?> GetIntentByVmAsync(string nodeId, string name, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        CreationIntentRow? row = await context.CreationIntents.AsNoTracking()
            .Where(intent => intent.NodeId == Id(nodeId) && intent.VmName == Text(name, 63))
            .OrderByDescending(intent => intent.CreatedAt).ThenByDescending(intent => intent.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        IpamCreationIntent intent = ReadIntent(row);
        EnsureIntentRead(intent, current);
        return intent;
    }

    internal async Task<IpamCreationEnvelope> ReadCreationEnvelopeAsync(IpamCreationIntent intent, CancellationToken cancellationToken = default)
    {
        IpamCreationIntent durable = await GetIntentAsync(intent.Id, cancellationToken) ?? throw Missing();
        if (intent.CreationId != durable.CreationId || intent.PlannedUuid != durable.PlannedUuid)
        {
            throw Conflict("The requested durable creation identity does not match.");
        }

        return UnprotectRequest(durable);
    }

    public async Task<IpamPage<IpamCreationIntent>> PendingIntentsAsync(string? after = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        ValidatePage(after, limit);
        await using ControlDbContext context = database.CreateContext();
        List<CreationIntentRow> rows = await context.CreationIntents.AsNoTracking()
            .Where(intent => intent.Id.CompareTo(after ?? string.Empty) > 0 && (intent.State == "reserved" || intent.State == "provisioning" || intent.State == "quarantined"))
            .OrderBy(intent => intent.Id).Take(limit + 1).ToListAsync(cancellationToken);
        return Page(rows.Select(ReadIntent).ToList(), limit, item => item.Id);
    }

    public async Task<IpamCreationIntent?> FindByVmAsync(string nodeId, string uuid, CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        CreationIntentRow? row = await context.CreationIntents.AsNoTracking()
            .SingleOrDefaultAsync(intent => intent.NodeId == Id(nodeId) && intent.PlannedUuid == Uuid(uuid), cancellationToken);
        return row is null ? null : ReadIntent(row);
    }

    public IpamCreationEnvelope UnprotectRequest(IpamCreationIntent intent)
    {
        if (string.IsNullOrEmpty(intent.ProtectedRequest))
        {
            throw new InvalidOperationException("The durable intent request is unavailable.");
        }

        IpamCreationEnvelope envelope = JsonSerializer.Deserialize<IpamCreationEnvelope>(_requests.Unprotect(intent.ProtectedRequest), _json) ?? throw new InvalidOperationException("The durable intent request is invalid.");
        if (envelope.CreationId != intent.CreationId || envelope.PlannedUuid != intent.PlannedUuid || envelope.AgentId != intent.AgentId || envelope.Mac != intent.Mac || envelope.ImageVersionId != intent.ImageVersionId || envelope.ImageHash != intent.ImageHash || envelope.UnmanagedAddress != intent.UnmanagedAddress || JsonSerializer.Serialize(envelope.Network, _json) != JsonSerializer.Serialize(intent.Network, _json))
        {
            throw new InvalidOperationException("The protected request does not match its durable identity.");
        }

        return envelope;
    }

    private static async Task<IpamPool?> ReadPoolAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        IpamPoolRow? row = await context.IpamPools.AsNoTracking().SingleOrDefaultAsync(pool => pool.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        int registered = await context.IpamAddresses.CountAsync(address => address.PoolId == id, cancellationToken);
        int available = await context.IpamAddresses.CountAsync(address => address.PoolId == id && address.BindingId == null, cancellationToken);
        List<IpamNodeBinding> bindings = await (
            from poolNode in context.IpamPoolNodes.AsNoTracking()
            join node in context.Nodes.AsNoTracking() on poolNode.NodeId equals node.Id
            where poolNode.PoolId == id
            orderby node.Name, poolNode.Bridge
            select new IpamNodeBinding(poolNode.NodeId, node.Name, poolNode.Bridge)).ToListAsync(cancellationToken);
        return new IpamPool(
            row.Id,
            row.Name,
            row.Cidr,
            row.Gateway,
            JsonSerializer.Deserialize<string[]>(row.DnsJson, _json) ?? [],
            JsonSerializer.Deserialize<string[]>(row.SearchJson, _json) ?? [],
            row.Enabled,
            bindings,
            row.Revision,
            Time(row.CreatedAt),
            Time(row.UpdatedAt),
            registered,
            row.Enabled ? available : 0,
            registered - available);
    }

    private static IQueryable<IpamBinding> BindingQuery(ControlDbContext context, IQueryable<IpamBindingRow> bindings)
    {
        return from binding in bindings
               join address in context.IpamAddresses.AsNoTracking() on binding.AddressId equals address.Id
               join intent in context.CreationIntents.AsNoTracking() on binding.IntentId equals intent.Id
               orderby binding.Id
               select new IpamBinding(
                   binding.Id,
                   binding.IntentId,
                   intent.CreationId,
                   binding.PoolId,
                   binding.AddressId,
                   address.Address,
                   intent.NodeId,
                   intent.NodeName,
                   intent.AgentId,
                   intent.VmName,
                   intent.PlannedUuid,
                   intent.Mac,
                   intent.ActorId,
                   intent.OperationId,
                   intent.ImageVersionId,
                   intent.ImageHash,
                   binding.State,
                   binding.Revision,
                   Time(binding.CreatedAt),
                   Time(binding.UpdatedAt));
    }

    private static async Task<IpamCreationIntent?> ReadIntentAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        CreationIntentRow? row = await context.CreationIntents.AsNoTracking().SingleOrDefaultAsync(intent => intent.Id == id, cancellationToken);
        return row is null ? null : ReadIntent(row);
    }

    private static IpamCreationIntent ReadIntent(CreationIntentRow row)
    {
        return new IpamCreationIntent(
            row.Id,
            row.CreationId,
            ReadUuid(row.PlannedUuid),
            row.NodeId,
            row.NodeName,
            row.AgentId,
            row.VmName,
            row.ActorId,
            row.ActorName,
            row.ImageVersionId,
            row.ImageHash,
            row.Mac,
            row.BindingId,
            row.NetworkJson is null ? null : JsonSerializer.Deserialize<IpamNetworkSnapshot>(row.NetworkJson, _json),
            row.Fingerprint,
            row.State,
            row.OperationId,
            row.CorrelationId,
            row.Revision,
            Time(row.CreatedAt),
            Time(row.UpdatedAt))
        {
            ProtectedRequest = row.RequestCipher,
            UnmanagedAddress = row.UnmanagedAddress,
        };
    }

    private static void EnsureIntentRead(IpamCreationIntent intent, AdminActor actor)
    {
        if (!actor.Can("vm.read", intent.NodeName) || (!actor.IsSuperAdministrator && intent.ActorId != actor.Id) || (intent.Network is not null && !actor.CanIpPool("ipam.read", intent.Network.PoolId, intent.NodeName)))
        {
            throw Forbidden();
        }
    }

    private static void EnsurePoolRead(IpamPool pool, AdminActor actor)
    {
        if (!actor.CanIpPool("ipam.read", pool.Id) || (!actor.AllNodes && !pool.NodeBindings.Any(binding => actor.CanIpPool("ipam.read", pool.Id, binding.NodeName))))
        {
            throw Forbidden();
        }
    }

    private static IpamPool VisiblePool(IpamPool pool, AdminActor actor, string? node)
    {
        return pool with { NodeBindings = pool.NodeBindings.Where(binding => actor.CanIpPool("ipam.read", pool.Id, binding.NodeName) && (node is null || binding.NodeName.Equals(node, StringComparison.OrdinalIgnoreCase))).ToArray() };
    }

    private void ValidatePage(string? after, int limit)
    {
        if (after is not null)
        {
            Id(after);
        }

        if (limit < 1 || limit > options.Value.MaxPageSize)
        {
            throw Invalid($"Page size must be between 1 and {options.Value.MaxPageSize}.");
        }
    }

    private static IpamPage<T> Page<T>(List<T> values, int limit, Func<T, string> id)
    {
        bool more = values.Count > limit;
        return new IpamPage<T>(values.Take(limit).ToArray(), more ? id(values[limit - 1]) : null);
    }

    private static DateTimeOffset Time(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static string ReadUuid(object value)
    {
        return value switch
        {
            Guid uuid when uuid != Guid.Empty => uuid.ToString("D"),
            string text => Uuid(text),
            _ => throw new InvalidOperationException("The stored creation UUID is invalid."),
        };
    }

    private static string Uuid(string value)
    {
        if (!Guid.TryParse(value, out Guid uuid) || uuid == Guid.Empty)
        {
            throw Invalid("A nonempty UUID is required.");
        }

        return uuid.ToString("D");
    }
}

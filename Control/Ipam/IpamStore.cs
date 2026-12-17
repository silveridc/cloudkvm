using Control.Data.Context;
using Control.Data.Entity;
using Control.Resources;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Control.Ipam;

public sealed partial class IpamStore(ControlDatabase database, AccessStore access, IDataProtectionProvider protection, IOptions<IpamOptions> options)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly Regex _bridge = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,14}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex _vmName = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex _hash = new("\\A[0-9a-fA-F]{64}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex _mac = new("\\A[0-9a-fA-F]{2}(:[0-9a-fA-F]{2}){5}\\z", RegexOptions.CultureInvariant);
    private readonly IDataProtector _requests = protection.CreateProtector("KvmControl.CreationIntent.Request.v1");

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        options.Value.Validate();

        // Access and resource components must already be initialized: their audit table and node FKs are required.
        await database.MigrateAsync(cancellationToken);
    }

    public async Task<IpamPool> SavePoolAsync(string? id, IpamPoolInput input, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        string name = Text(input.Name, 100);
        IpamIpv4Cidr cidr = IpamIpv4.ParseCidr(input.Cidr);
        string? gateway = string.IsNullOrEmpty(input.Gateway) ? null : IpamIpv4.Format(IpamIpv4.Parse(input.Gateway));
        if (gateway is not null && !cidr.IsUsable(IpamIpv4.Parse(gateway)))
        {
            throw Invalid("Gateway must be a usable unicast address inside the pool.");
        }

        IReadOnlyList<string> dns = ValidateDns(input.DnsServers);
        IReadOnlyList<string> search = ValidateSearch(input.SearchDomains);
        if (input.NodeBindings is null || input.NodeBindings.Count > 256)
        {
            throw Invalid("At most 256 node/bridge associations are allowed.");
        }

        IpamNodeBindingInput[] bindings = input.NodeBindings.Select(item => new IpamNodeBindingInput(Id(item.NodeId), Bridge(item.Bridge))).ToArray();
        if (bindings.Distinct().Count() != bindings.Length)
        {
            throw Invalid("Duplicate node/bridge association.");
        }

        string key = id is null ? Guid.NewGuid().ToString("N") : Id(id);
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            Manage(current);
            IpamPool? before = id is null ? null : await ReadPoolAsync(context, key, cancellationToken) ?? throw Missing();
            if (before is not null)
            {
                Revision(input.Revision, before.Revision);
            }

            if (await context.IpamPools.AnyAsync(pool => pool.Id != key && pool.FirstAddress <= (long)cidr.Broadcast && pool.LastAddress >= (long)cidr.Network, cancellationToken))
            {
                throw Conflict("Pool overlaps an existing managed pool in the single address conflict domain.");
            }

            if (await context.CreationIntents.AnyAsync(intent => intent.UnmanagedAddressValue >= (long)cidr.Network && intent.UnmanagedAddressValue <= (long)cidr.Broadcast && intent.State != "released", cancellationToken))
            {
                throw Conflict("Pool contains an active durable creation's unmanaged static address.");
            }

            foreach (IpamNodeBindingInput binding in bindings)
            {
                if (!await context.Nodes.AnyAsync(node => node.Id == binding.NodeId, cancellationToken))
                {
                    throw Invalid("Associated node does not exist.");
                }
            }

            if (before is not null)
            {
                bool networkChanged = before.Cidr != cidr.ToString() || before.Gateway != gateway || !before.DnsServers.SequenceEqual(dns) || !before.SearchDomains.SequenceEqual(search) || !before.NodeBindings.Select(item => new IpamNodeBindingInput(item.NodeId, item.Bridge)).ToHashSet().SetEquals(bindings);
                if (networkChanged)
                {
                    if (await context.IpamBindings.AnyAsync(binding => binding.PoolId == key && binding.State != "released", cancellationToken))
                    {
                        throw Conflict("Pool network settings and node associations cannot change while bindings are occupied.");
                    }
                }

                List<IpamAddressRow> addresses = await context.IpamAddresses.AsNoTracking().Where(address => address.PoolId == key).ToListAsync(cancellationToken);
                foreach (IpamAddressRow address in addresses)
                {
                    uint value = checked((uint)address.AddressValue);
                    if (!cidr.IsUsable(value) || (gateway is not null && value == IpamIpv4.Parse(gateway)))
                    {
                        throw Conflict("Registered addresses are incompatible with the new CIDR or gateway.");
                    }
                }
            }

            DateTime now = DateTime.UtcNow;
            if (before is null)
            {
                context.IpamPools.Add(new IpamPoolRow
                {
                    Id = key,
                    Name = name,
                    Cidr = cidr.ToString(),
                    FirstAddress = (long)cidr.Network,
                    LastAddress = (long)cidr.Broadcast,
                    Gateway = gateway,
                    DnsJson = JsonSerializer.Serialize(dns, _json),
                    SearchJson = JsonSerializer.Serialize(search, _json),
                    Enabled = input.Enabled,
                    Revision = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }
            else
            {
                int changed = await context.IpamPools.Where(pool => pool.Id == key && pool.Revision == before.Revision)
                    .ExecuteUpdateAsync(
                        update => update
                        .SetProperty(pool => pool.Name, name)
                        .SetProperty(pool => pool.Cidr, cidr.ToString())
                        .SetProperty(pool => pool.FirstAddress, (long)cidr.Network)
                        .SetProperty(pool => pool.LastAddress, (long)cidr.Broadcast)
                        .SetProperty(pool => pool.Gateway, gateway)
                        .SetProperty(pool => pool.DnsJson, JsonSerializer.Serialize(dns, _json))
                        .SetProperty(pool => pool.SearchJson, JsonSerializer.Serialize(search, _json))
                        .SetProperty(pool => pool.Enabled, input.Enabled)
                        .SetProperty(pool => pool.Revision, pool => pool.Revision + 1)
                        .SetProperty(pool => pool.UpdatedAt, now),
                        cancellationToken);
                if (changed != 1)
                {
                    throw Conflict("Pool revision changed concurrently.");
                }
            }

            await context.IpamPoolNodes.Where(item => item.PoolId == key).ExecuteDeleteAsync(cancellationToken);
            context.IpamPoolNodes.AddRange(bindings.Select(binding => new IpamPoolNodeRow { PoolId = key, NodeId = binding.NodeId, Bridge = binding.Bridge }));

            await context.SaveChangesAsync(cancellationToken);
            IpamPool after = (await ReadPoolAsync(context, key, cancellationToken))!;
            await AuditAsync(context, current, before is null ? "ipam.pool.create" : "ipam.pool.update", key, correlation, before, after, cancellationToken);
            return after;
        },
            cancellationToken);
    }

    public async Task DeletePoolAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        await MutateAsync(
            actor,
            async (context, current) =>
        {
            Manage(current);
            string key = Id(id);
            IpamPool pool = await ReadPoolAsync(context, key, cancellationToken) ?? throw Missing();
            Revision(revision, pool.Revision);
            if (await context.IpamBindings.AnyAsync(binding => binding.PoolId == key, cancellationToken))
            {
                throw Conflict("Pool has retained binding history; disable it instead of deleting its tombstones.");
            }

            await context.IpamAddresses.Where(address => address.PoolId == key).ExecuteDeleteAsync(cancellationToken);
            await context.IpamPoolNodes.Where(binding => binding.PoolId == key).ExecuteDeleteAsync(cancellationToken);
            await context.IpamPools.Where(item => item.Id == key && item.Revision == revision).ExecuteDeleteAsync(cancellationToken);
            await AuditAsync(context, current, "ipam.pool.delete", key, correlation, pool, null, cancellationToken);
            return true;
        },
            cancellationToken);
    }

    public async Task<IReadOnlyList<IpamAddress>> RegisterAddressesAsync(string poolId, IpamAddressRegistration input, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        if (input.Addresses is null || input.Addresses.Count < 1 || input.Addresses.Count > options.Value.MaxRegisteredAddressesPerPool)
        {
            throw Invalid("Registration must contain a bounded, nonempty list of individual IPv4 addresses.");
        }

        uint[] addresses = input.Addresses.Select(IpamIpv4.Parse).ToArray();
        if (addresses.Distinct().Count() != addresses.Length)
        {
            throw Invalid("Duplicate address in registration.");
        }

        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            Manage(current);
            string key = Id(poolId);
            IpamPool pool = await ReadPoolAsync(context, key, cancellationToken) ?? throw Missing();
            Revision(input.Revision, pool.Revision);
            if ((long)pool.RegisteredAddresses + addresses.Length > options.Value.MaxRegisteredAddressesPerPool)
            {
                throw Conflict("Pool registered-address quota exceeded.");
            }

            IpamIpv4Cidr cidr = IpamIpv4.ParseCidr(pool.Cidr);
            List<IpamAddress> result = [];
            foreach (uint address in addresses)
            {
                if (!cidr.IsUsable(address) || (pool.Gateway is not null && address == IpamIpv4.Parse(pool.Gateway)))
                {
                    throw Invalid("Addresses must be usable unicast pool members, excluding network, broadcast and gateway.");
                }

                string addressId = Guid.NewGuid().ToString("N");
                string text = IpamIpv4.Format(address);
                context.IpamAddresses.Add(new IpamAddressRow { Id = addressId, PoolId = key, AddressValue = (long)address, Address = text, Revision = 1 });
                result.Add(new IpamAddress(addressId, key, text, pool.Enabled ? "available" : "unavailable", null, 1));
            }

            int changed = await context.IpamPools.Where(item => item.Id == key && item.Revision == pool.Revision)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Revision, item => item.Revision + 1).SetProperty(item => item.UpdatedAt, DateTime.UtcNow), cancellationToken);
            if (changed != 1)
            {
                throw Conflict("Pool revision changed concurrently.");
            }

            await AuditAsync(
                context,
                current,
                "ipam.address.register",
                key,
                correlation,
                null,
                new IpamAddressesAuditPayload(result.Select(item => item.Address).ToArray()),
                cancellationToken);
            return (IReadOnlyList<IpamAddress>)result;
        },
            cancellationToken);
    }

    public async Task DeleteAddressAsync(string poolId, string addressId, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        await MutateAsync(
            actor,
            async (context, current) =>
        {
            Manage(current);
            string poolKey = Id(poolId);
            string addressKey = Id(addressId);
            IpamAddressRow row = await context.IpamAddresses.SingleOrDefaultAsync(item => item.Id == addressKey && item.PoolId == poolKey, cancellationToken) ?? throw Missing();
            Revision(revision, row.Revision);
            if (row.BindingId is not null)
            {
                throw Conflict("Occupied addresses cannot be removed.");
            }

            context.IpamAddresses.Remove(row);
            int changed = await context.IpamPools.Where(item => item.Id == poolKey)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(item => item.Revision, item => item.Revision + 1).SetProperty(item => item.UpdatedAt, DateTime.UtcNow),
                    cancellationToken);
            if (changed != 1)
            {
                throw Missing();
            }

            await AuditAsync(
                context,
                current,
                "ipam.address.delete",
                addressKey,
                correlation,
                new IpamAddressAuditPayload(row.Address, poolKey),
                null,
                cancellationToken);
            return true;
        },
            cancellationToken);
    }

    public async Task EnsureNotInManagedPoolAsync(string address, CancellationToken cancellationToken = default)
    {
        string host = (address ?? string.Empty).Split('/')[0];
        uint value = IpamIpv4.Parse(host);
        await using ControlDbContext context = database.CreateContext();
        if (await context.IpamPools.AnyAsync(pool => pool.FirstAddress <= (long)value && pool.LastAddress >= (long)value, cancellationToken))
        {
            throw Conflict("Static address belongs to a managed IPAM pool; select the pool for atomic allocation instead.");
        }
    }

    private static async Task EnsureNotInManagedPoolAsync(ControlDbContext context, string address, CancellationToken cancellationToken)
    {
        uint value = IpamIpv4.Parse(address);
        if (await context.IpamPools.AnyAsync(pool => pool.FirstAddress <= (long)value && pool.LastAddress >= (long)value, cancellationToken))
        {
            throw Conflict("Static address belongs to a managed IPAM pool; select the pool for atomic allocation instead.");
        }
    }

    private async Task<T> MutateAsync<T>(AdminActor? actor, Func<ControlDbContext, AdminActor, Task<T>> mutation, CancellationToken cancellationToken, bool acquireImage = false)
    {
        try
        {
            await using ControlDbContext context = database.CreateContext();
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await context.LockAccessAsync(cancellationToken);
            await context.LockResourcesAsync(cancellationToken);
            if (acquireImage)
            {
                await context.LockImagesAsync(cancellationToken);
            }

            await context.LockIpamAsync(cancellationToken);
            AdminActor current = actor is null ? SystemActor() : await LiveActorAsync(actor, cancellationToken);
            T result = await mutation(context, current);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            throw Conflict("The address or durable request identity already exists.");
        }
        catch (Exception exception) when (ControlDatabase.IsForeignKeyViolation(exception))
        {
            throw Conflict("The resource is still referenced by an association, occupied binding or retained tombstone.");
        }
    }

    private async Task<AdminActor> LiveActorAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        return await access.GetActorAsync(actor.Id, cancellationToken) ?? throw Forbidden();
    }

    private static AdminActor SystemActor()
    {
        return new AdminActor("ipam-lifecycle", "ipam-lifecycle", "IPAM lifecycle", "reader", false, []);
    }

    private static void Manage(AdminActor actor)
    {
        if (!actor.Can("ipam.manage") || !actor.AllNodes || !actor.AllIpPools)
        {
            throw Forbidden();
        }
    }

    private static Task AuditAsync(ControlDbContext context, AdminActor actor, string action, string target, string correlation, object? before, object? after, CancellationToken cancellationToken)
    {
        return AuditWriter.WriteAsync(context, new AuditEntry(actor.Id, actor.UserName, action, target, "Succeeded", CorrelationId: correlation, Changes: JsonSerializer.Serialize(new IpamAuditDiffPayload(before, after), _json)), cancellationToken);
    }

    private sealed record IpamAddressesAuditPayload(string[] Addresses);

    private sealed record IpamAddressAuditPayload(string Address, string PoolId);

    private sealed record IpamAuditDiffPayload(object? Before, object? After);

    private static IReadOnlyList<string> ValidateDns(IReadOnlyList<string>? addresses)
    {
        if (addresses is null || addresses.Count > 8)
        {
            throw Invalid("At most eight DNS server addresses are allowed.");
        }

        string[] result = addresses.Select(value => IpamIpv4.Format(IpamIpv4.Parse(value))).ToArray();
        if (result.Any(value => !IpamIpv4.IsUnicast(IpamIpv4.Parse(value))) || result.Distinct(StringComparer.Ordinal).Count() != result.Length)
        {
            throw Invalid("DNS server addresses must be distinct unicast IPv4 addresses.");
        }

        return result;
    }

    private static IReadOnlyList<string> ValidateSearch(IReadOnlyList<string>? domains)
    {
        if (domains is null || domains.Count > 6)
        {
            throw Invalid("At most six DNS search domains are allowed.");
        }

        string[] result = domains.Select(value => Text(value, 253).ToLowerInvariant()).ToArray();
        foreach (string domain in result)
        {
            if (domain.Split('.').Any(label => label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-' || label.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
            {
                throw Invalid("DNS search domains must contain valid ASCII DNS labels.");
            }
        }

        if (result.Distinct(StringComparer.Ordinal).Count() != result.Length)
        {
            throw Invalid("Duplicate DNS search domain.");
        }

        return result;
    }

    private static string Text(string? text, int maximum)
    {
        string value = text ?? string.Empty;
        if (value != value.Trim() || value.Length < 1 || value.Length > maximum || value.Any(char.IsControl))
        {
            throw Invalid("Text value is missing, too long or contains control characters.");
        }

        return value;
    }

    private static string Id(string? value)
    {
        if (value is null || value.Length != 32 || !Guid.TryParseExact(value, "N", out Guid parsed) || parsed.ToString("N") != value)
        {
            throw Invalid("A lowercase 32-character resource ID is required.");
        }

        return value;
    }

    private static string Bridge(string? value)
    {
        if (value is null || !_bridge.IsMatch(value))
        {
            throw Invalid("A valid Linux bridge interface name is required.");
        }

        return value;
    }

    private static void Revision(long supplied, long current)
    {
        if (supplied != current)
        {
            throw Conflict("Resource revision has changed; reload before editing.");
        }
    }

    private static ResourceException Invalid(string message)
    {
        return new ResourceException(message, StatusCodes.Status400BadRequest);
    }

    private static ResourceException Conflict(string message)
    {
        return new ResourceException(message, StatusCodes.Status409Conflict);
    }

    private static ResourceException Forbidden()
    {
        return new ResourceException("Permission denied.", StatusCodes.Status403Forbidden);
    }

    private static ResourceException Missing()
    {
        return new ResourceException("IPAM resource not found.", StatusCodes.Status404NotFound);
    }
}

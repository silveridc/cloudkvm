using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace Control.Ipam;

internal sealed record VmNetworkPlan(string Mac, string Bridge, string Source, string? Address, string? Gateway, IReadOnlyList<string> DnsServers);

public sealed partial class IpamStore
{
    // UUID -> plain planned IPv4. Inventory callers supply their already pinned VM batch.
    public async Task<IReadOnlyDictionary<string, string>> ReadPrimaryIpsAsync(
        NodeResource identity,
        IReadOnlyList<VirtualMachineResponse> virtualMachines,
        AdminActor actor,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        if (virtualMachines.Count == 0 || !identity.Enabled || identity.AgentId is null)
        {
            return result;
        }

        HashSet<ExpectedVmIdentity> expected = [];
        foreach (VirtualMachineResponse vm in virtualMachines)
        {
            if ((vm.NodeId is null || vm.NodeId == identity.Id) && Guid.TryParseExact(vm.Uuid, "D", out Guid uuid) && uuid != Guid.Empty)
            {
                expected.Add(new ExpectedVmIdentity(uuid.ToString("D"), vm.Name));
            }
        }

        if (expected.Count == 0)
        {
            return result;
        }

        AdminActor current = await RequireNetworkReaderAsync(identity, actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        foreach (string[] batch in expected.Select(vm => vm.Uuid).Distinct().Chunk(1024))
        {
            // Do not fetch encrypted host requests, including Cloud-init, for inventory.
            List<CreationIntentRow> rows = await NetworkRows(context, identity)
                .Where(row => batch.Contains(row.PlannedUuid) && (row.NetworkJson != null || row.UnmanagedAddress != null))
                .Select(row => new CreationIntentRow
                {
                    PlannedUuid = row.PlannedUuid,
                    VmName = row.VmName,
                    ActorId = row.ActorId,
                    ImageVersionId = row.ImageVersionId,
                    NetworkJson = row.NetworkJson,
                    BindingId = row.BindingId,
                    UnmanagedAddress = row.UnmanagedAddress,
                })
                .ToListAsync(cancellationToken);
            foreach (CreationIntentRow row in rows)
            {
                if (!expected.Contains(new ExpectedVmIdentity(row.PlannedUuid, row.VmName)))
                {
                    continue;
                }

                try
                {
                    IpamNetworkSnapshot? network = row.NetworkJson is null ? null : JsonSerializer.Deserialize<IpamNetworkSnapshot>(row.NetworkJson, _json);
                    if (CanReadPlan(current, identity.Name, row.ActorId, row.ImageVersionId, row.BindingId, network, row.UnmanagedAddress)
                        && (network?.Address ?? row.UnmanagedAddress) is { } address)
                    {
                        result[row.PlannedUuid] = IpamIpv4.Format(IpamIpv4.Parse(address));
                    }
                }
                catch (Exception exception) when (exception is JsonException or ResourceException)
                {
                    // A damaged snapshot must not break inventory or reveal its contents.
                }
            }
        }

        return result;
    }

    internal async Task<VmNetworkPlan?> ReadNetworkPlanAsync(NodeResource identity, string name, string uuid, AdminActor actor, CancellationToken cancellationToken)
    {
        AdminActor current = await RequireNetworkReaderAsync(identity, actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        CreationIntentRow? row = await NetworkRows(context, identity)
            .SingleOrDefaultAsync(candidate => candidate.PlannedUuid == uuid && candidate.VmName == name, cancellationToken);
        return row is null ? null : ReadPlan(row, current);
    }

    private static IQueryable<CreationIntentRow> NetworkRows(ControlDbContext context, NodeResource identity)
    {
        return context.CreationIntents.AsNoTracking().Where(row => row.NodeId == identity.Id && row.AgentId == identity.AgentId
            && row.NodeName == identity.Name && row.Action == "vm.create" && row.State == "bound"
            && context.NodeAgents.Any(agent => agent.NodeId == row.NodeId && agent.AgentId == row.AgentId));
    }

    private VmNetworkPlan? ReadPlan(CreationIntentRow row, AdminActor current)
    {
        if (row.State != "bound")
        {
            return null;
        }

        try
        {
            IpamCreationIntent intent = ReadIntent(row);
            if (!CanReadPlan(current, intent.NodeName, intent.ActorId, intent.ImageVersionId, intent.BindingId, intent.Network, intent.UnmanagedAddress))
            {
                return null;
            }

            if (intent.Network is { } network)
            {
                if (network.PrefixLength is < 0 or > 30 || !_mac.IsMatch(intent.Mac))
                {
                    return null;
                }

                string ip = IpamIpv4.Format(IpamIpv4.Parse(network.Address));
                string? router = network.Gateway is null ? null : IpamIpv4.Format(IpamIpv4.Parse(network.Gateway));
                return new VmNetworkPlan(intent.Mac, Bridge(network.Bridge), "ipam", $"{ip}/{network.PrefixLength}", router, ValidateDns(network.DnsServers));
            }

            // Only the protected request retains the static prefix and non-pool DNS overrides.
            IpamCreationEnvelope envelope = UnprotectRequest(intent);
            CreateVirtualMachineRequest? request = JsonSerializer.Deserialize<CreateVirtualMachineRequest>(envelope.FinalRequestJson, _json);
            if (request?.Name != intent.Name || request.MacAddress != intent.Mac || request.ImageVersionId != intent.ImageVersionId
                || request.IpPoolId is not null || request.CloudInit is not { } cloud)
            {
                return null;
            }

            if (intent.UnmanagedAddress is null)
            {
                return cloud.Ipv4Address == "dhcp" ? new VmNetworkPlan(intent.Mac, request.BridgeName, "dhcp", null, null, cloud.DnsServers ?? []) : null;
            }

            if (!request.AllowUnmanagedStaticAddress || cloud.Ipv4Address?.Split('/') is not [string address, string prefix]
                || address != intent.UnmanagedAddress || !byte.TryParse(prefix, out byte length) || length > 32)
            {
                return null;
            }

            string? gateway = string.IsNullOrEmpty(cloud.Ipv4Gateway) ? null : cloud.Ipv4Gateway;
            return new VmNetworkPlan(intent.Mac, request.BridgeName, "static", $"{address}/{length}", gateway, cloud.DnsServers ?? []);
        }
        catch (Exception exception) when (exception is JsonException or CryptographicException or InvalidOperationException or FormatException or ResourceException)
        {
            return null;
        }
    }

    private async Task<AdminActor> RequireNetworkReaderAsync(NodeResource identity, AdminActor actor, CancellationToken cancellationToken)
    {
        AdminActor current = await LiveActorAsync(actor, cancellationToken);
        if (!actor.Can("vm.read", identity.Name) || !current.Can("vm.read", identity.Name))
        {
            throw Forbidden();
        }

        return current;
    }

    // Match the original provisioning read policy. Inaccessible plans are absent, even in lists.
    private static bool CanReadPlan(AdminActor actor, string node, string owner, string imageId, string? bindingId, IpamNetworkSnapshot? network, string? unmanagedAddress)
    {
        return actor.Can("vm.read", node) && actor.CanImage("images.read", imageId, node)
            && (actor.IsSuperAdministrator || (owner == actor.Id && unmanagedAddress is null))
            && (network is null ? bindingId is null : bindingId is not null && unmanagedAddress is null && actor.CanIpPool("ipam.read", network.PoolId, node));
    }

    private readonly record struct ExpectedVmIdentity(string Uuid, string Name);
}

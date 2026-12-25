using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Response;
using Microsoft.EntityFrameworkCore;

namespace Control.Services;

public sealed class AdvancedFeatureStore(ControlDatabase database)
{
    public async Task<IReadOnlyList<VmFirewallRuleResponse>> ListFirewallRulesAsync(string nodeId, string vmUuid, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<VmFirewallRuleRow> rows = await context.VmFirewallRules.AsNoTracking()
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid)
            .OrderBy(row => row.Priority)
            .ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);
        return rows.Select(ToFirewallResponse).ToArray();
    }

    public async Task<VmFirewallRuleResponse> AddFirewallRuleAsync(VmFirewallRuleRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.VmFirewallRules.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToFirewallResponse(row);
    }

    public async Task<bool> DeleteFirewallRuleAsync(string nodeId, string vmUuid, string ruleId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmFirewallRules
            .Where(row => row.Id == ruleId && row.NodeId == nodeId && row.VmUuid == vmUuid)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<FloatingIpResponse>> ListFloatingIpsAsync(string nodeId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<FloatingIpRow> rows = await context.FloatingIps.AsNoTracking()
            .Where(row => row.NodeId == nodeId)
            .OrderBy(row => row.Address)
            .ToListAsync(cancellationToken);
        return rows.Select(ToFloatingIpResponse).ToArray();
    }

    public async Task<FloatingIpResponse> AddFloatingIpAsync(FloatingIpRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.FloatingIps.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToFloatingIpResponse(row);
    }

    public async Task<FloatingIpResponse?> BindFloatingIpAsync(string nodeId, string id, string vmUuid, string vmName, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        FloatingIpRow? row = await context.FloatingIps.SingleOrDefaultAsync(item => item.Id == id && item.NodeId == nodeId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        row.State = "bound";
        row.VmUuid = vmUuid;
        row.VmName = vmName;
        row.UpdatedAt = nowUtc;
        await context.SaveChangesAsync(cancellationToken);
        return ToFloatingIpResponse(row);
    }

    public async Task<FloatingIpResponse?> UnbindFloatingIpAsync(string nodeId, string id, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        FloatingIpRow? row = await context.FloatingIps.SingleOrDefaultAsync(item => item.Id == id && item.NodeId == nodeId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        row.State = "available";
        row.VmUuid = null;
        row.VmName = null;
        row.UpdatedAt = nowUtc;
        await context.SaveChangesAsync(cancellationToken);
        return ToFloatingIpResponse(row);
    }

    public async Task<bool> DeleteFloatingIpAsync(string nodeId, string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.FloatingIps
            .Where(row => row.Id == id && row.NodeId == nodeId && row.State == "available")
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<BandwidthTemplateResponse>> ListBandwidthTemplatesAsync(string nodeId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<BandwidthTemplateRow> rows = await context.BandwidthTemplates.AsNoTracking()
            .Where(row => row.NodeId == nodeId)
            .OrderBy(row => row.Name)
            .ToListAsync(cancellationToken);
        return rows.Select(ToBandwidthResponse).ToArray();
    }

    public async Task<BandwidthTemplateResponse> AddBandwidthTemplateAsync(BandwidthTemplateRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.BandwidthTemplates.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToBandwidthResponse(row);
    }

    public async Task<bool> DeleteBandwidthTemplateAsync(string nodeId, string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.BandwidthTemplates
            .Where(row => row.Id == id && row.NodeId == nodeId)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<HaPolicyResponse>> ListHaPoliciesAsync(string nodeId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<HaPolicyRow> rows = await context.HaPolicies.AsNoTracking()
            .Where(row => row.NodeId == nodeId)
            .OrderByDescending(row => row.Priority)
            .ThenBy(row => row.VmName)
            .ToListAsync(cancellationToken);
        return rows.Select(ToHaResponse).ToArray();
    }

    public async Task<HaPolicyResponse> UpsertHaPolicyAsync(string nodeId, string vmUuid, string vmName, bool enabled, int priority, int maxRestarts, bool requireQuorum, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        HaPolicyRow? existing = await context.HaPolicies.SingleOrDefaultAsync(row => row.NodeId == nodeId && row.VmUuid == vmUuid, cancellationToken);
        if (existing is null)
        {
            existing = new HaPolicyRow
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = nodeId,
                VmUuid = vmUuid,
                VmName = vmName,
                Enabled = enabled,
                Priority = priority,
                MaxRestarts = maxRestarts,
                RequireQuorum = requireQuorum,
                State = enabled ? "armed" : "disabled",
                UpdatedAt = nowUtc,
            };
            context.HaPolicies.Add(existing);
        }
        else
        {
            existing.VmName = vmName;
            existing.Enabled = enabled;
            existing.Priority = priority;
            existing.MaxRestarts = maxRestarts;
            existing.RequireQuorum = requireQuorum;
            existing.State = enabled ? "armed" : "disabled";
            existing.UpdatedAt = nowUtc;
        }

        await context.SaveChangesAsync(cancellationToken);
        return ToHaResponse(existing);
    }

    public async Task<bool> DeleteHaPolicyAsync(string nodeId, string vmUuid, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.HaPolicies
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<ReplicationJobResponse>> ListReplicationJobsAsync(string nodeId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<ReplicationJobRow> rows = await context.ReplicationJobs.AsNoTracking()
            .Where(row => row.NodeId == nodeId)
            .OrderBy(row => row.VmName)
            .ToListAsync(cancellationToken);
        return rows.Select(ToReplicationResponse).ToArray();
    }

    public async Task<ReplicationJobResponse> AddReplicationJobAsync(ReplicationJobRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.ReplicationJobs.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToReplicationResponse(row);
    }

    public async Task<bool> DeleteReplicationJobAsync(string nodeId, string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.ReplicationJobs
            .Where(row => row.Id == id && row.NodeId == nodeId)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public static VmFirewallRuleResponse ToFirewallResponse(VmFirewallRuleRow row)
    {
        return new VmFirewallRuleResponse(row.Id, row.VmUuid, row.VmName, row.Direction, row.Protocol, row.PortRange, row.Cidr, row.Action, row.Priority, row.Enabled, row.Notes, new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }

    public static FloatingIpResponse ToFloatingIpResponse(FloatingIpRow row)
    {
        return new FloatingIpResponse(row.Id, row.Address, row.State, row.VmUuid, row.VmName, row.Notes, new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }

    public static BandwidthTemplateResponse ToBandwidthResponse(BandwidthTemplateRow row)
    {
        return new BandwidthTemplateResponse(row.Id, row.Name, row.InboundMbps, row.OutboundMbps, row.TotalBytesPerSecond, row.TotalIops, new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }

    public static HaPolicyResponse ToHaResponse(HaPolicyRow row)
    {
        return new HaPolicyResponse(row.Id, row.VmUuid, row.VmName, row.Enabled, row.Priority, row.MaxRestarts, row.RequireQuorum, row.State, new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }

    public static ReplicationJobResponse ToReplicationResponse(ReplicationJobRow row)
    {
        return new ReplicationJobResponse(row.Id, row.VmUuid, row.VmName, row.TargetNode, row.IntervalHours, row.Enabled, row.LastStatus, new DateTimeOffset(DateTime.SpecifyKind(row.NextRunAt, DateTimeKind.Utc)), new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }
}

using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Response;
using Microsoft.EntityFrameworkCore;

namespace Control.Services;

public sealed class VmBackupStore(ControlDatabase database)
{
    public async Task<VmBackupPolicyRow?> GetPolicyAsync(string nodeId, string vmUuid, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmBackupPolicies.AsNoTracking()
            .SingleOrDefaultAsync(row => row.NodeId == nodeId && row.VmUuid == vmUuid, cancellationToken);
    }

    public async Task<IReadOnlyList<VmBackupPolicyRow>> ListDuePoliciesAsync(DateTime nowUtc, int limit, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmBackupPolicies.AsNoTracking()
            .Where(row => row.Enabled && row.NextRunAt <= nowUtc)
            .OrderBy(row => row.NextRunAt)
            .Take(Math.Clamp(limit, 1, 50))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VmBackupPolicyRow>> ListEnabledPoliciesAsync(CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmBackupPolicies.AsNoTracking()
            .Where(row => row.Enabled)
            .ToListAsync(cancellationToken);
    }

    public async Task<VmBackupPolicyResponse> UpsertPolicyAsync(
        string nodeId,
        string nodeName,
        string vmUuid,
        string vmName,
        bool enabled,
        int intervalHours,
        int retentionCount,
        int retentionDays,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        VmBackupPolicyRow? existing = await context.VmBackupPolicies
            .SingleOrDefaultAsync(row => row.NodeId == nodeId && row.VmUuid == vmUuid, cancellationToken);
        DateTime nextRunAt = nowUtc.AddHours(intervalHours);
        if (existing is null)
        {
            existing = new VmBackupPolicyRow
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = nodeId,
                NodeName = nodeName,
                VmUuid = vmUuid,
                VmName = vmName,
                Enabled = enabled,
                IntervalHours = intervalHours,
                RetentionCount = retentionCount,
                RetentionDays = retentionDays,
                NextRunAt = nextRunAt,
                Revision = 1,
                UpdatedAt = nowUtc,
            };
            context.VmBackupPolicies.Add(existing);
        }
        else
        {
            bool wasEnabled = existing.Enabled;
            existing.NodeName = nodeName;
            existing.VmName = vmName;
            existing.Enabled = enabled;
            existing.IntervalHours = intervalHours;
            existing.RetentionCount = retentionCount;
            existing.RetentionDays = retentionDays;
            if (enabled && (!wasEnabled || existing.NextRunAt < nowUtc))
            {
                existing.NextRunAt = nextRunAt;
            }

            existing.Revision += 1;
            existing.UpdatedAt = nowUtc;
        }

        await context.SaveChangesAsync(cancellationToken);
        return ToPolicyResponse(existing);
    }

    public async Task<bool> DeletePolicyAsync(string nodeId, string vmUuid, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        int deleted = await context.VmBackupPolicies
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }

    public async Task MarkPolicyRunAsync(string policyId, string status, DateTime runAtUtc, DateTime nextRunAtUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await context.VmBackupPolicies
            .Where(row => row.Id == policyId)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(row => row.LastRunAt, runAtUtc)
                    .SetProperty(row => row.LastStatus, status)
                    .SetProperty(row => row.NextRunAt, nextRunAtUtc)
                    .SetProperty(row => row.Revision, row => row.Revision + 1)
                    .SetProperty(row => row.UpdatedAt, runAtUtc),
                cancellationToken);
    }

    public async Task<IReadOnlyList<VmBackupRecordRow>> ListBackupsAsync(string nodeId, string vmUuid, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmBackups.AsNoTracking()
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid && row.State != "deleted")
            .OrderByDescending(row => row.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VmBackupRecordRow>> ListPrunableBackupsAsync(
        string nodeId,
        string vmUuid,
        int retentionCount,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<VmBackupRecordRow> active = await context.VmBackups.AsNoTracking()
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid && row.State == "ready")
            .OrderByDescending(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        return SelectPrunable(active, retentionCount, nowUtc);
    }

    public static IReadOnlyList<VmBackupRecordRow> SelectPrunable(
        IReadOnlyList<VmBackupRecordRow> readyBackupsNewestFirst,
        int retentionCount,
        DateTime nowUtc)
    {
        int keepCount = Math.Clamp(retentionCount, 1, 100);
        List<VmBackupRecordRow> prunable = [];
        for (int index = 0; index < readyBackupsNewestFirst.Count; index++)
        {
            VmBackupRecordRow row = readyBackupsNewestFirst[index];
            bool overCount = index >= keepCount;
            bool expired = row.ExpiresAt is { } expiresAt && expiresAt <= nowUtc;
            if (overCount || expired)
            {
                prunable.Add(row);
            }
        }

        return prunable;
    }

    public async Task AddBackupAsync(VmBackupRecordRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.VmBackups.Add(row);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkBackupDeletedAsync(string backupId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await context.VmBackups
            .Where(row => row.Id == backupId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, "deleted"),
                cancellationToken);
    }

    public static VmBackupPolicyResponse ToPolicyResponse(VmBackupPolicyRow row)
    {
        return new VmBackupPolicyResponse(
            row.Id,
            row.NodeId,
            row.NodeName,
            row.VmUuid,
            row.VmName,
            row.Enabled,
            row.IntervalHours,
            row.RetentionCount,
            row.RetentionDays,
            new DateTimeOffset(DateTime.SpecifyKind(row.NextRunAt, DateTimeKind.Utc)),
            row.LastRunAt is { } lastRun ? new DateTimeOffset(DateTime.SpecifyKind(lastRun, DateTimeKind.Utc)) : null,
            row.LastStatus,
            row.Revision,
            new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)));
    }
}

using Control.Data.Entity;
using Control.Interface;
using Control.Resources;
using Kvm.Protos;
using Microsoft.Extensions.DependencyInjection;

namespace Control.Services;

// Runs scheduled VM backups and prunes expired or excess backups according to each enabled policy.
public sealed class VmBackupSchedulerService(
    IServiceScopeFactory scopeFactory,
    ILogger<VmBackupSchedulerService> logger) : BackgroundService
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_pollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await RunDuePoliciesAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Scheduled backup sweep failed.");
            }
        }
    }

    private async Task RunDuePoliciesAsync(CancellationToken cancellationToken)
    {
        DateTime nowUtc = DateTime.UtcNow;
        using IServiceScope scope = scopeFactory.CreateScope();
        VmBackupStore backupStore = scope.ServiceProvider.GetRequiredService<VmBackupStore>();
        VmProtectionService protection = scope.ServiceProvider.GetRequiredService<VmProtectionService>();
        ResourceStore resourceStore = scope.ServiceProvider.GetRequiredService<ResourceStore>();
        IClusterClientFactory clientFactory = scope.ServiceProvider.GetRequiredService<IClusterClientFactory>();

        IReadOnlyList<VmBackupPolicyRow> duePolicies = await backupStore.ListDuePoliciesAsync(nowUtc, 10, cancellationToken);
        foreach (VmBackupPolicyRow policy in duePolicies)
        {
            DateTime nextRunAt = nowUtc.AddHours(Math.Clamp(policy.IntervalHours, 1, 720));
            try
            {
                NodeResource identity = await resourceStore.GetNodeIdentityAsync(policy.NodeName, cancellationToken);
                if (identity.AgentId is null || !clientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
                {
                    await backupStore.MarkPolicyRunAsync(policy.Id, "unavailable", nowUtc, nextRunAt, cancellationToken);
                    continue;
                }

                string backupId = $"auto-{nowUtc:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
                await protection.ExecuteBackupCreateAsync(
                    identity,
                    identity.AgentId,
                    client,
                    policy.VmName,
                    policy.VmUuid,
                    backupId,
                    $"Scheduled backup ({policy.IntervalHours}h)",
                    policy.Id,
                    policy.RetentionDays,
                    "scheduler",
                    Guid.NewGuid().ToString("N"),
                    cancellationToken);

                await PruneAsync(backupStore, client, identity.AgentId, policy, nowUtc, cancellationToken);
                await backupStore.MarkPolicyRunAsync(policy.Id, "succeeded", nowUtc, nextRunAt, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Scheduled backup failed for VM {VmName} on {NodeName}.", policy.VmName, policy.NodeName);
                await backupStore.MarkPolicyRunAsync(policy.Id, "failed", nowUtc, nextRunAt, cancellationToken);
            }
        }
    }

    private async Task PruneAsync(
        VmBackupStore backupStore,
        ClusterAgent.ClusterAgentClient client,
        string agentId,
        VmBackupPolicyRow policy,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<VmBackupRecordRow> prunable = await backupStore.ListPrunableBackupsAsync(
            policy.NodeId,
            policy.VmUuid,
            policy.RetentionCount,
            nowUtc,
            cancellationToken);
        foreach (VmBackupRecordRow record in prunable)
        {
            try
            {
                await client.DeleteVirtualMachineBackupAsync(
                    new DeleteVmBackupRequest
                    {
                        Name = record.VmName,
                        ExpectedUuid = record.VmUuid,
                        ExpectedAgentId = agentId,
                        BackupId = record.Id,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(60),
                    cancellationToken: cancellationToken);
                await backupStore.MarkBackupDeletedAsync(record.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Failed to prune expired backup {BackupId} for VM {VmName}.", record.Id, record.VmName);
            }
        }
    }
}

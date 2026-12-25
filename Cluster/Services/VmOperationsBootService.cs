using Cluster.Interface;
using System.Globalization;

namespace Cluster.Services;

public sealed record VmHostBoot(string BootId, double UptimeSeconds);

public interface IVmHostBootSource
{
    Task<VmHostBoot> ReadAsync(CancellationToken cancellationToken);
}

public sealed class VmOperationsHostBootSource : IVmHostBootSource
{
    public async Task<VmHostBoot> ReadAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("Controlled host boot startup requires Linux.");
        }

        string boot = (await File.ReadAllTextAsync("/proc/sys/kernel/random/boot_id", cancellationToken)).Trim();
        string uptime = (await File.ReadAllTextAsync("/proc/uptime", cancellationToken)).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        if (!Guid.TryParseExact(boot, "D", out Guid parsed) || parsed == Guid.Empty
            || !double.TryParse(uptime, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) || !double.IsFinite(seconds) || seconds < 0)
        {
            throw new InvalidOperationException("The host boot identity or uptime is unavailable.");
        }

        return new VmHostBoot(parsed.ToString("D"), seconds);
    }
}

public sealed class VmOperationsBootService(
    IOptions<VmOperationsBootOptions> options,
    IVmHostBootSource bootSource,
    IVmBootFence fence,
    IVirshClient virsh,
    VmOperationsService operations,
    ILogger<VmOperationsBootService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ProcessBootAsync(stoppingToken);
    }

    public async Task ProcessBootAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        try
        {
            VmHostBoot boot = await bootSource.ReadAsync(cancellationToken);
            if (!fence.TryClaim(boot.BootId))
            {
                return;
            }

            int window = options.Value.StartupWindowSeconds;
            if (window is < 1 or > 1800 || boot.UptimeSeconds < 0 || !double.IsFinite(boot.UptimeSeconds) || boot.UptimeSeconds > window)
            {
                logger.LogInformation("VM autostart skipped outside the configured host startup window; this boot remains fenced.");
                return;
            }

            IReadOnlyList<VirshVirtualMachine> domains = await virsh.ListVirtualMachinesAsync(cancellationToken);
            List<VmOperationTarget> selected = new();
            foreach (VirshVirtualMachine domain in domains)
            {
                try
                {
                    VmPolicySnapshot policy = await operations.GetAsync(domain.Name, domain.Uuid, cancellationToken);
                    if (policy.Policy.AutoStart)
                    {
                        selected.Add(new(domain.Name, domain.Uuid));
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or VirshCommandException or IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(exception, "VM {Name} was excluded from controlled host startup because its policy could not be verified.", domain.Name);
                }
            }

            // Host boot uses one globally sorted pass, bounded to the managed-host limit of 4096 VMs.
            if (selected.Count == 0)
            {
                return;
            }

            IReadOnlyList<VmOperationResult> results = await operations.BatchAsync("start", selected, cancellationToken, autoStartOnly: true);
            foreach (VmOperationResult result in results)
            {
                logger.LogInformation("Controlled host startup VM {Name} ({Uuid}): {Status}.", result.Name, result.Uuid, result.Status);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Controlled VM host startup was cancelled; the boot fence is retained.");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Controlled VM host startup stopped; no automatic replay is scheduled.");
        }
    }
}

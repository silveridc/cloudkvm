using Cluster.Interface;
using Kvm.Protos;

namespace Cluster.Services;

// Host CPU uses two /proc/stat samples 200 ms apart; guest CPU uses deltas across calls.
// First samples, counter resets and unavailable metrics remain unset.
public sealed class NodeMetricsCollector(
    IVirshClient virshClient,
    IOptions<Models.Options.ProvisioningOptions> provisioningOptions,
    ILogger<NodeMetricsCollector> logger,
    TimeProvider? clock = null) : INodeMetricsCollector
{
    private const int _hostCpuSamplingMilliseconds = 200;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly NodeMetricsSampler _sampler = new();
    private Dictionary<Guid, (bool Managed, long CheckedAt)> _inactive = [];
    private long _lastSample;
    private NodeMetricsReply? _latest;

    public async Task<NodeMetricsReply> GetNodeMetricsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Coalesce overlapping Control pollers without advancing the baseline twice.
            if (_latest is not null && _clock.GetElapsedTime(_lastSample) < TimeSpan.FromSeconds(2))
            {
                return _latest;
            }

            NodeMetricsReply reply = new() { Host = await CollectHostMetricsAsync(cancellationToken) };
            try
            {
                await CollectVirtualMachineMetricsAsync(reply, cancellationToken);
                _latest = reply;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _sampler.Reset();
                _latest = null;
                logger.LogWarning(exception, "Unable to collect virtual machine metrics from libvirt.");
            }

            return reply;
        }
        catch (OperationCanceledException)
        {
            _sampler.Reset();
            _latest = null;
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HostMetrics> CollectHostMetricsAsync(CancellationToken cancellationToken)
    {
        HostMetrics metrics = new()
        {
            VirtualMachineDirectory = provisioningOptions.Value.VirtualMachineDirectory,
        };

        if (!OperatingSystem.IsLinux())
        {
            return metrics;
        }

        try
        {
            ProcStatSample before = NodeMetricsParser.ParseProcStat(await File.ReadAllTextAsync("/proc/stat", cancellationToken));
            await Task.Delay(_hostCpuSamplingMilliseconds, cancellationToken);
            ProcStatSample after = NodeMetricsParser.ParseProcStat(await File.ReadAllTextAsync("/proc/stat", cancellationToken));

            if (NodeMetricsParser.ComputeCpuUsageRatio(before, after) is { } cpuUsageRatio)
            {
                metrics.CpuUsageRatio = cpuUsageRatio;
            }

            if (after.LogicalProcessorCount > 0)
            {
                metrics.LogicalCpuCount = (uint)after.LogicalProcessorCount;
            }

            ProcMemInfo memory = NodeMetricsParser.ParseMemInfo(await File.ReadAllTextAsync("/proc/meminfo", cancellationToken));
            if (memory.TotalBytes is { } totalBytes)
            {
                metrics.MemoryTotalBytes = totalBytes;
            }

            if (memory.AvailableBytes is { } availableBytes)
            {
                metrics.MemoryAvailableBytes = availableBytes;
            }

            ProcUptime uptime = NodeMetricsParser.ParseUptime(await File.ReadAllTextAsync("/proc/uptime", cancellationToken));
            if (uptime.UptimeSeconds is { } uptimeSeconds)
            {
                metrics.UptimeSeconds = uptimeSeconds;
            }

            if (GetDirectoryDiskBytes(metrics.VirtualMachineDirectory) is { } disk)
            {
                metrics.DiskTotalBytes = disk.TotalBytes;
                metrics.DiskAvailableBytes = disk.AvailableBytes;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Unable to collect host metrics from procfs.");
        }

        return metrics;
    }

    private async Task CollectVirtualMachineMetricsAsync(NodeMetricsReply reply, CancellationToken cancellationToken)
    {
        IReadOnlyList<NodeMetricsIdentity> before = await ListAsync(cancellationToken);
        string output = await virshClient.GetDomainStatsAsync(cancellationToken);
        long timestamp = _clock.GetTimestamp();
        reply.SampledAtUnixMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        Dictionary<Guid, NodeMetricsIdentity> after = (await ListAsync(cancellationToken)).ToDictionary(item => item.Uuid);
        NodeMetricsIdentity[] stable = before.Where(item => after.GetValueOrDefault(item.Uuid) == item).ToArray();
        (IReadOnlyList<NodeMetricsIdentity> managed, bool complete) = await FilterManagedAsync(stable, timestamp, cancellationToken);
        if (complete && stable.Length == before.Count && stable.Length == after.Count)
        {
            reply.ManagedVirtualMachineCount = (uint)managed.Count;
            reply.ActiveVirtualMachineCount = (uint)managed.Count(vm => vm.DomainId >= 0);
        }

        _sampler.Append(reply, managed, NodeMetricsParser.ParseDomainStats(output), _clock.GetElapsedTime(_lastSample, timestamp));
        _lastSample = timestamp;
    }

    private async Task<IReadOnlyList<NodeMetricsIdentity>> ListAsync(CancellationToken cancellationToken)
    {
        if (virshClient is INodeMetricsInventory inventory)
        {
            return await inventory.ListAsync(cancellationToken);
        }

        IReadOnlyList<VirshVirtualMachine> managed = await virshClient.ListVirtualMachinesAsync(cancellationToken);
        return managed.Select(vm => new NodeMetricsIdentity(Guid.Parse(vm.Uuid), vm.Id, vm.Name)).ToArray();
    }

    private async Task<(IReadOnlyList<NodeMetricsIdentity> Managed, bool Complete)> FilterManagedAsync(NodeMetricsIdentity[] stable, long timestamp, CancellationToken cancellationToken)
    {
        if (virshClient is not INodeMetricsInventory)
        {
            return (stable, true);
        }

        // Recheck active UUIDs every time. Cache only stopped guests for up to one minute.
        (bool Managed, long CheckedAt)?[] results = new (bool, long)?[stable.Length];
        ParallelOptions options = new() { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, stable.Length), options, async (index, token) =>
        {
            NodeMetricsIdentity item = stable[index];
            try
            {
                results[index] = item.DomainId < 0 && _inactive.TryGetValue(item.Uuid, out (bool Managed, long CheckedAt) cached)
                    && _clock.GetElapsedTime(cached.CheckedAt, timestamp) < TimeSpan.FromMinutes(1)
                    ? cached
                    : (await virshClient.IsManagedAsync(item.Uuid.ToString("D"), token), timestamp);
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Unable to verify ownership for metrics of domain {Uuid}.", item.Uuid);
            }
        });

        bool complete = true;
        Dictionary<Guid, (bool Managed, long CheckedAt)> next = [];
        List<NodeMetricsIdentity> managed = [];
        for (int index = 0; index < stable.Length; index++)
        {
            NodeMetricsIdentity item = stable[index];
            if (results[index] is not { } result)
            {
                complete = false;
                continue;
            }

            if (item.DomainId < 0)
            {
                next[item.Uuid] = result;
            }

            if (result.Managed)
            {
                managed.Add(item);
            }
        }

        _inactive = next;
        return (managed, complete);
    }

    private static (ulong TotalBytes, ulong AvailableBytes)? GetDirectoryDiskBytes(string directory)
    {
        try
        {
            List<string> driveNames = DriveInfo.GetDrives().Select(drive => drive.Name).ToList();
            string? driveName = NodeMetricsParser.SelectDriveNameForDirectory(directory, driveNames);
            if (driveName is null)
            {
                return null;
            }

            DriveInfo drive = new(driveName);
            if (!drive.IsReady || drive.TotalSize == 0)
            {
                return null;
            }

            return ((ulong)drive.TotalSize, (ulong)drive.AvailableFreeSpace);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

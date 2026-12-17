using Kvm.Protos;

namespace Cluster.Services;

// One generation per successful bulk sample. Replacing it also evicts stopped or missing guests.
public sealed class NodeMetricsSampler
{
    private const ulong _maxKiB = ulong.MaxValue / 1024;
    private Dictionary<Guid, Sample> _previous = [];

    public void Reset()
    {
        _previous.Clear();
    }

    public void Append(NodeMetricsReply reply, IReadOnlyList<NodeMetricsIdentity> managed, IReadOnlyList<VirshDomainStats> domains, TimeSpan elapsed)
    {
        Dictionary<Guid, Sample> next = [];
        Dictionary<string, NodeMetricsIdentity> active = managed.Where(vm => vm.DomainId >= 0).ToDictionary(vm => vm.Name, StringComparer.Ordinal);
        foreach (IGrouping<string, VirshDomainStats> group in domains.GroupBy(domain => domain.Name, StringComparer.Ordinal))
        {
            if (!active.TryGetValue(group.Key, out NodeMetricsIdentity? identity) || group.Count() != 1)
            {
                continue;
            }

            VirshDomainStats current = group.First();
            VirtualMachineMetrics metrics = new() { Name = identity.Name, Uuid = identity.Uuid.ToString("D"), DomainId = identity.DomainId };
            if (current.VirtualCpuCurrent is > 0 and uint count)
            {
                metrics.AllocatedVirtualCpuCount = count;
            }

            if (current.BalloonCurrentKiB is > 0 and <= _maxKiB and ulong currentKiB)
            {
                metrics.AllocatedMemoryBytes = currentKiB * 1024;
            }

            // Guest MemTotal and MemAvailable. Balloon size, maximum and process RSS are not guest usage.
            if (current.BalloonAvailableKiB is > 0 and <= _maxKiB and ulong total
                && current.BalloonUsableKiB is ulong usable && usable <= total
                && (current.BalloonLastUpdate is not ulong updated
                    || (updated is > 0 and <= long.MaxValue && (reply.SampledAtUnixMs / 1000) - (long)updated is >= 0 and <= 120)))
            {
                metrics.MemoryUsedBytes = (total - usable) * 1024;
            }

            if (_previous.TryGetValue(identity.Uuid, out Sample? before) && before.Identity == identity
                && elapsed > TimeSpan.Zero && elapsed <= TimeSpan.FromMinutes(2)
                && !(current.CpuTimeNanoseconds < before.Stats.CpuTimeNanoseconds))
            {
                AddRates(metrics, before.Stats, current, elapsed);
            }

            next.Add(identity.Uuid, new Sample(identity, current));
            reply.VirtualMachines.Add(metrics);
        }

        _previous = next;
    }

    private static void AddRates(VirtualMachineMetrics metrics, VirshDomainStats before, VirshDomainStats current, TimeSpan elapsed)
    {
        if (before.CpuTimeNanoseconds is ulong previousCpu && current.CpuTimeNanoseconds is ulong cpu
            && current.VirtualCpuCurrent is uint count && count == before.VirtualCpuCurrent
            && NodeMetricsParser.ComputeCpuTimeRatio(previousCpu, cpu, elapsed, count) is double ratio)
        {
            metrics.CpuUsageRatio = ratio;
        }

        if (Rate(before.Interfaces, current.Interfaces, elapsed, item => item.ReadBytes) is double rx)
        {
            metrics.RxBytesPerSecond = rx;
        }

        if (Rate(before.Interfaces, current.Interfaces, elapsed, item => item.WriteBytes) is double tx)
        {
            metrics.TxBytesPerSecond = tx;
        }

        if (Rate(before.Disks, current.Disks, elapsed, item => item.ReadBytes) is double read)
        {
            metrics.ReadBytesPerSecond = read;
        }

        if (Rate(before.Disks, current.Disks, elapsed, item => item.WriteBytes) is double write)
        {
            metrics.WriteBytesPerSecond = write;
        }

        if (Rate(before.Disks, current.Disks, elapsed, item => item.ReadRequests) is double readIops)
        {
            metrics.ReadIops = readIops;
        }

        if (Rate(before.Disks, current.Disks, elapsed, item => item.WriteRequests) is double writeIops)
        {
            metrics.WriteIops = writeIops;
        }
    }

    private static double? Rate(
        IReadOnlyDictionary<string, NodeMetricsCounters> before,
        IReadOnlyDictionary<string, NodeMetricsCounters> current,
        TimeSpan elapsed,
        Func<NodeMetricsCounters, ulong?> select)
    {
        if (current.Count == 0 || before.Count != current.Count)
        {
            return null;
        }

        double delta = 0;
        foreach ((string name, NodeMetricsCounters item) in current)
        {
            if (!before.TryGetValue(name, out NodeMetricsCounters? previous) || select(previous) is not ulong from
                || select(item) is not ulong to || to < from)
            {
                return null;
            }

            delta += to - from;
        }

        return delta / elapsed.TotalSeconds;
    }

    private sealed record Sample(NodeMetricsIdentity Identity, VirshDomainStats Stats);
}

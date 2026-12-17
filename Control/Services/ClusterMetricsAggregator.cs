using Kvm.Protos;

namespace Control.Services;

public static class ClusterMetricsAggregator
{
    public static ClusterVirtualMachineSummaryResponse Summarize(NodeMetricsReply? snapshot)
    {
        if (snapshot is null)
        {
            return SummarizeVirtualMachines([]) with { ActiveCount = null };
        }

        ClusterVirtualMachineSummaryResponse totals = SummarizeVirtualMachines(snapshot.VirtualMachines);
        int? active = snapshot.HasActiveVirtualMachineCount && snapshot.ActiveVirtualMachineCount <= int.MaxValue
            ? (int)snapshot.ActiveVirtualMachineCount
            : null;
        int? managed = snapshot.HasManagedVirtualMachineCount && snapshot.ManagedVirtualMachineCount <= int.MaxValue && snapshot.ManagedVirtualMachineCount >= (active ?? totals.Count)
            ? (int)snapshot.ManagedVirtualMachineCount
            : null;

        // Older agents only returned active samples. Keep the required count field for existing clients.
        return totals with { Count = managed ?? active ?? totals.Count, ManagedCount = managed, ActiveCount = active };
    }

    public static IReadOnlyDictionary<Guid, VirtualMachineMetrics> IndexByUuid(NodeMetricsReply reply)
    {
        Dictionary<Guid, VirtualMachineMetrics> index = [];
        HashSet<Guid> seen = [];
        foreach (VirtualMachineMetrics vm in reply.VirtualMachines)
        {
            if (!Guid.TryParseExact(vm.Uuid, "D", out Guid uuid) || uuid == Guid.Empty)
            {
                continue;
            }

            if (!seen.Add(uuid) || string.IsNullOrWhiteSpace(vm.Name))
            {
                index.Remove(uuid);
                continue;
            }

            index.Add(uuid, vm);
        }

        return index;
    }

    public static ClusterVirtualMachineMetricsResponse ToResponse(VirtualMachineMetrics metrics)
    {
        return new ClusterVirtualMachineMetricsResponse(
            metrics.HasCpuUsageRatio && metrics.CpuUsageRatio is >= 0 and <= 1 ? metrics.CpuUsageRatio : null,
            metrics.HasMemoryUsedBytes ? metrics.MemoryUsedBytes : null,
            metrics.HasAllocatedVirtualCpuCount ? metrics.AllocatedVirtualCpuCount : null,
            metrics.HasAllocatedMemoryBytes ? metrics.AllocatedMemoryBytes : null)
        {
            RxBytesPerSecond = Rate(metrics.HasRxBytesPerSecond, metrics.RxBytesPerSecond),
            TxBytesPerSecond = Rate(metrics.HasTxBytesPerSecond, metrics.TxBytesPerSecond),
            ReadBytesPerSecond = Rate(metrics.HasReadBytesPerSecond, metrics.ReadBytesPerSecond),
            WriteBytesPerSecond = Rate(metrics.HasWriteBytesPerSecond, metrics.WriteBytesPerSecond),
            ReadIops = Rate(metrics.HasReadIops, metrics.ReadIops),
            WriteIops = Rate(metrics.HasWriteIops, metrics.WriteIops),
        };
    }

    private static double? Rate(bool present, double value)
    {
        return present && double.IsFinite(value) && value >= 0 ? value : null;
    }

    // Skip missing fields per metric; a total stays null when every value is missing. Memory is returned in MiB.
    public static ClusterVirtualMachineSummaryResponse SummarizeVirtualMachines(IReadOnlyList<VirtualMachineMetrics> virtualMachines)
    {
        ulong? allocatedVirtualCpuCount = null;
        ulong? allocatedMemoryMiB = null;
        ulong virtualCpuSum = 0;
        ulong memoryBytesSum = 0;
        bool anyVirtualCpu = false;
        bool anyMemory = false;

        foreach (VirtualMachineMetrics virtualMachine in virtualMachines)
        {
            if (virtualMachine.HasAllocatedVirtualCpuCount)
            {
                virtualCpuSum += virtualMachine.AllocatedVirtualCpuCount;
                anyVirtualCpu = true;
            }

            if (virtualMachine.HasAllocatedMemoryBytes)
            {
                memoryBytesSum += virtualMachine.AllocatedMemoryBytes;
                anyMemory = true;
            }
        }

        if (anyVirtualCpu)
        {
            allocatedVirtualCpuCount = virtualCpuSum;
        }

        if (anyMemory)
        {
            allocatedMemoryMiB = memoryBytesSum / (1024UL * 1024UL);
        }

        return new ClusterVirtualMachineSummaryResponse(virtualMachines.Count, allocatedVirtualCpuCount, allocatedMemoryMiB);
    }
}

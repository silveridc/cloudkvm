using System.Globalization;

namespace Cluster.Services;

public sealed partial class VirshClient : IVmResourceLimitCommands
{
    public async Task SetInterfaceResourceLimitsLiveAsync(string uuid, string mac, VmResourceLimitNetworkRate? inbound, VmResourceLimitNetworkRate? outbound, CancellationToken cancellationToken)
    {
        RequireResourceLimitUuid(uuid);
        if (!VmResourceLimitXml.IsMac(mac) || (inbound is null && outbound is null))
        {
            throw new ArgumentException("An exact MAC and at least one direction are required.");
        }

        List<string> arguments = ["domiftune", uuid, mac, "--live"];
        if (inbound is not null)
        {
            arguments.AddRange(["--inbound", FormatResourceLimitRate(inbound)]);
        }

        if (outbound is not null)
        {
            arguments.AddRange(["--outbound", FormatResourceLimitRate(outbound)]);
        }

        await RunAsync(arguments, cancellationToken);
    }

    public async Task SetDiskResourceLimitsLiveAsync(string uuid, VmDiskResourceLimit limits, CancellationToken cancellationToken)
    {
        RequireResourceLimitUuid(uuid);

        // Reuse the same target/range/combination validation as persistent updates.
        VmResourceLimitXml.Validate(new VmResourceLimitUpdate(
                new string('0', 64),
                DiskTarget: limits.DiskTarget,
                TotalBytesPerSecond: limits.TotalBytesPerSecond,
                ReadBytesPerSecond: limits.ReadBytesPerSecond,
                WriteBytesPerSecond: limits.WriteBytesPerSecond,
                TotalIops: limits.TotalIops,
                ReadIops: limits.ReadIops,
                WriteIops: limits.WriteIops));
        if ((limits.TotalBytesPerSecond > 0 && (limits.ReadBytesPerSecond > 0 || limits.WriteBytesPerSecond > 0))
            || (limits.TotalIops > 0 && (limits.ReadIops > 0 || limits.WriteIops > 0)))
        {
            throw new ArgumentException("Total and directional disk limits are mutually exclusive.");
        }

        await RunAsync(
            [
                "blkdeviotune", uuid, limits.DiskTarget, "--live",
                "--total-bytes-sec", limits.TotalBytesPerSecond.ToString(CultureInfo.InvariantCulture),
                "--read-bytes-sec", limits.ReadBytesPerSecond.ToString(CultureInfo.InvariantCulture),
                "--write-bytes-sec", limits.WriteBytesPerSecond.ToString(CultureInfo.InvariantCulture),
                "--total-iops-sec", limits.TotalIops.ToString(CultureInfo.InvariantCulture),
                "--read-iops-sec", limits.ReadIops.ToString(CultureInfo.InvariantCulture),
                "--write-iops-sec", limits.WriteIops.ToString(CultureInfo.InvariantCulture),
            ],
            cancellationToken);
    }

    private static void RequireResourceLimitUuid(string uuid)
    {
        if (!Guid.TryParseExact(uuid, "D", out Guid parsed) || parsed == Guid.Empty)
        {
            throw new ArgumentException("An exact domain UUID is required.");
        }
    }

    private static string FormatResourceLimitRate(VmResourceLimitNetworkRate rate)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{rate.Average},{rate.Peak},{rate.Burst}");
    }
}

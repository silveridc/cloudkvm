using System.Globalization;

namespace Cluster.Services;

// Missing domstats fields remain null; CPU time is ns and balloon memory is KiB.
public sealed record VirshDomainStats(
    string Name,
    ulong? CpuTimeNanoseconds,
    uint? VirtualCpuCurrent,
    uint? VirtualCpuMaximum,
    ulong? BalloonCurrentKiB,
    ulong? BalloonMaximumKiB,
    ulong? State)
{
    public ulong? BalloonAvailableKiB { get; init; }

    public ulong? BalloonUsableKiB { get; init; }

    public ulong? BalloonLastUpdate { get; init; }

    public IReadOnlyDictionary<string, NodeMetricsCounters> Interfaces { get; init; } = new Dictionary<string, NodeMetricsCounters>();

    public IReadOnlyDictionary<string, NodeMetricsCounters> Disks { get; init; } = new Dictionary<string, NodeMetricsCounters>();
}

public sealed record NodeMetricsCounters(ulong? ReadBytes, ulong? WriteBytes, ulong? ReadRequests, ulong? WriteRequests);

public sealed record NodeMetricsIdentity(Guid Uuid, int DomainId, string Name);

internal interface INodeMetricsInventory
{
    Task<IReadOnlyList<NodeMetricsIdentity>> ListAsync(CancellationToken cancellationToken);
}

public sealed record ProcMemInfo(ulong? TotalBytes, ulong? AvailableBytes);

public sealed record ProcUptime(ulong? UptimeSeconds);

// idle excludes iowait, which is not monotonic on some kernels and counts as busy here.
public sealed record ProcStatSample(ulong Idle, ulong Total, int LogicalProcessorCount);

public static class NodeMetricsParser
{
    // Missing aggregate cpu data yields a zero sample; iowait counts as busy.
    public static ProcStatSample ParseProcStat(string content)
    {
        ulong idle = 0;
        ulong total = 0;
        bool sawCpuLine = false;
        int logicalProcessorCount = 0;

        foreach (string line in content.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (fields.Length < 2)
            {
                continue;
            }

            // Field order: user nice system idle iowait irq softirq steal ...
            if (string.Equals(fields[0], "cpu", StringComparison.Ordinal))
            {
                sawCpuLine = true;
                ulong[] values = ParseUlongs(fields, 1);
                for (int index = 0; index < values.Length; index++)
                {
                    total += values[index];
                    if (index == 3)
                    {
                        idle += values[index];
                    }
                }
            }
            else if (fields[0].StartsWith("cpu", StringComparison.Ordinal) && uint.TryParse(fields[0].AsSpan("cpu".Length), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                logicalProcessorCount++;
            }
        }

        return sawCpuLine ? new ProcStatSample(idle, total, logicalProcessorCount) : new ProcStatSample(0, 0, 0);
    }

    // Returns a 0-1 ratio, or null if total time stalls or idle moves backwards.
    public static double? ComputeCpuUsageRatio(ProcStatSample before, ProcStatSample after)
    {
        if (after.Total <= before.Total)
        {
            return null;
        }

        if (after.Idle < before.Idle)
        {
            return null;
        }

        return 1.0 - ((double)(after.Idle - before.Idle) / (after.Total - before.Total));
    }

    // Converts kernel kB (KiB) to bytes; missing fields stay null.
    // MemAvailable falls back to MemFree on older kernels.
    public static ProcMemInfo ParseMemInfo(string content)
    {
        ulong? totalKiB = null;
        ulong? availableKiB = null;
        ulong? freeKiB = null;

        foreach (string line in content.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            string key = line[..separator].Trim();
            string valueText = line[(separator + 1)..].Trim();
            string unit = "kB";
            int unitSeparator = valueText.IndexOf(' ');
            if (unitSeparator >= 0)
            {
                unit = valueText[(unitSeparator + 1)..].Trim();
                valueText = valueText[..unitSeparator].Trim();
            }

            // Ignore other units rather than misreading the kernel's kB convention.
            if (!string.Equals(unit, "kB", StringComparison.Ordinal)
                || !ulong.TryParse(valueText, NumberStyles.None, CultureInfo.InvariantCulture, out ulong valueKiB))
            {
                continue;
            }

            if (string.Equals(key, "MemTotal", StringComparison.Ordinal))
            {
                totalKiB = valueKiB;
            }
            else if (string.Equals(key, "MemAvailable", StringComparison.Ordinal))
            {
                availableKiB = valueKiB;
            }
            else if (string.Equals(key, "MemFree", StringComparison.Ordinal))
            {
                freeKiB = valueKiB;
            }
        }

        // MemAvailable includes reclaimable cache; older kernels only expose MemFree.
        ulong? availableBytes = (availableKiB ?? freeKiB) is { } kiB ? kiB * 1024 : null;
        return new ProcMemInfo(totalKiB is { } total ? total * 1024 : null, availableBytes);
    }

    // Floors uptime to seconds; invalid or negative input remains null.
    public static ProcUptime ParseUptime(string content)
    {
        string firstToken = content.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (!double.TryParse(firstToken, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return new ProcUptime(null);
        }

        return new ProcUptime((ulong)Math.Floor(seconds));
    }

    // virsh list --all --uuid --id --name prints UUID, runtime id (or '-') and name, in that order.
    public static IReadOnlyList<NodeMetricsIdentity> ParseInventory(string output)
    {
        List<NodeMetricsIdentity> identities = [];
        HashSet<Guid> seen = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] fields = line.Split(' ', 3, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            int id = -1;
            if (fields.Length != 3 || !Guid.TryParseExact(fields[0], "D", out Guid uuid) || uuid == Guid.Empty
                || (fields[1] != "-" && !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out id))
                || !seen.Add(uuid) || !names.Add(fields[2]))
            {
                throw new FormatException("Invalid or ambiguous domain inventory.");
            }

            identities.Add(new NodeMetricsIdentity(uuid, id, fields[2]));
        }

        return identities;
    }

    public static List<VirshDomainStats> ParseDomainStats(string output)
    {
        List<VirshDomainStats> domains = [];
        string? currentName = null;
        Dictionary<string, string> values = new(StringComparer.Ordinal);

        foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Domain:", StringComparison.Ordinal))
            {
                FlushDomain(domains, currentName, values);
                currentName = line.StartsWith("Domain: '", StringComparison.Ordinal) && line.EndsWith('\'') && line.Length > "Domain: ''".Length
                    ? line["Domain: '".Length..^1]
                    : null;
                values = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }

            foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int separator = token.IndexOf('=');
                if (separator <= 0 || separator == token.Length - 1)
                {
                    continue;
                }

                string key = token[..separator];
                if (!values.TryAdd(key, token[(separator + 1)..]))
                {
                    values[key] = string.Empty;
                }
            }
        }

        FlushDomain(domains, currentName, values);
        return domains;
    }

    private static void FlushDomain(List<VirshDomainStats> domains, string? name, Dictionary<string, string> values)
    {
        if (name is null || values.Count == 0)
        {
            return;
        }

        domains.Add(new VirshDomainStats(
            name,
            ParseUlong(values.GetValueOrDefault("cpu.time")),
            ParseUInt(values.GetValueOrDefault("vcpu.current")),
            ParseUInt(values.GetValueOrDefault("vcpu.maximum")),
            ParseUlong(values.GetValueOrDefault("balloon.current")),
            ParseUlong(values.GetValueOrDefault("balloon.maximum")),
            ParseUlong(values.GetValueOrDefault("state.state")))
        {
            BalloonAvailableKiB = ParseUlong(values.GetValueOrDefault("balloon.available")),
            BalloonUsableKiB = ParseUlong(values.GetValueOrDefault("balloon.usable")),
            BalloonLastUpdate = values.TryGetValue("balloon.last-update", out string? updated) ? ParseUlong(updated) ?? 0 : null,
            Interfaces = ParseDevices(values, "net"),
            Disks = ParseDevices(values, "block"),
        });
    }

    private static Dictionary<string, NodeMetricsCounters> ParseDevices(Dictionary<string, string> values, string group)
    {
        Dictionary<string, NodeMetricsCounters> devices = new(StringComparer.Ordinal);
        string prefix = group + ".";
        HashSet<uint> indexes = [];
        foreach (string key in values.Keys)
        {
            int end = key.StartsWith(prefix, StringComparison.Ordinal) ? key.IndexOf('.', prefix.Length) : -1;
            if (end > prefix.Length
                && uint.TryParse(key.AsSpan(prefix.Length, end - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out uint index))
            {
                indexes.Add(index);
            }
        }

        if (values.TryGetValue(prefix + "count", out string? count) && ParseUInt(count) != indexes.Count)
        {
            return devices;
        }

        foreach (uint index in indexes)
        {
            string key = prefix + index.ToString(CultureInfo.InvariantCulture) + ".";
            string? name = values.GetValueOrDefault(key + "name");
            if (string.IsNullOrWhiteSpace(name) || index >= indexes.Count || devices.ContainsKey(name))
            {
                return [];
            }

            devices[name] = group == "net"
                ? new NodeMetricsCounters(ParseUlong(values.GetValueOrDefault(key + "rx.bytes")), ParseUlong(values.GetValueOrDefault(key + "tx.bytes")), null, null)
                : new NodeMetricsCounters(
                    ParseUlong(values.GetValueOrDefault(key + "rd.bytes")),
                    ParseUlong(values.GetValueOrDefault(key + "wr.bytes")),
                    ParseUlong(values.GetValueOrDefault(key + "rd.reqs")),
                    ParseUlong(values.GetValueOrDefault(key + "wr.reqs")));
        }

        return devices;
    }

    // Nanosecond CPU deltas are normalized by elapsed time and current guest vCPUs, capped at 1.
    // Invalid intervals, zero CPU count and counter resets yield null.
    public static double? ComputeCpuTimeRatio(ulong previousCpuTimeNanoseconds, ulong currentCpuTimeNanoseconds, TimeSpan elapsed, uint logicalCpuCount)
    {
        if (elapsed <= TimeSpan.Zero || logicalCpuCount == 0 || currentCpuTimeNanoseconds < previousCpuTimeNanoseconds)
        {
            return null;
        }

        double elapsedNanoseconds = elapsed.TotalSeconds * 1_000_000_000.0 * logicalCpuCount;
        if (elapsedNanoseconds <= 0)
        {
            return null;
        }

        return Math.Min((currentCpuTimeNanoseconds - previousCpuTimeNanoseconds) / elapsedNanoseconds, 1.0);
    }

    // Longest mount prefix at a path boundary wins, so /var cannot match /varlib.
    public static string? SelectDriveNameForDirectory(string directory, IEnumerable<string> driveNames)
    {
        string normalizedDirectory = NormalizeForPrefixMatch(directory);
        string? best = null;
        int bestLength = -1;

        foreach (string driveName in driveNames)
        {
            string normalizedDrive = NormalizeForPrefixMatch(driveName);
            bool isRoot = normalizedDrive is "/" or "\\" || (normalizedDrive.Length == 3 && normalizedDrive[1] == ':' && (normalizedDrive[2] == '\\' || normalizedDrive[2] == '/'));
            bool matches = normalizedDirectory.StartsWith(normalizedDrive, StringComparison.OrdinalIgnoreCase)
                && (isRoot
                    || normalizedDirectory.Length == normalizedDrive.Length
                    || normalizedDirectory[normalizedDrive.Length] is '/' or '\\');
            if (matches && normalizedDrive.Length > bestLength)
            {
                best = driveName;
                bestLength = normalizedDrive.Length;
            }
        }

        return best;
    }

    private static string NormalizeForPrefixMatch(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        return trimmed.Length == 0 ? path[..1] : trimmed;
    }

    private static ulong? ParseUlong(string? value)
    {
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) ? parsed : null;
    }

    private static uint? ParseUInt(string? value)
    {
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) && parsed <= uint.MaxValue ? (uint)parsed : null;
    }

    private static ulong[] ParseUlongs(string[] fields, int start)
    {
        List<ulong> values = [];
        for (int index = start; index < fields.Length; index++)
        {
            if (ulong.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
            {
                values.Add(value);
            }
        }

        return [.. values];
    }
}

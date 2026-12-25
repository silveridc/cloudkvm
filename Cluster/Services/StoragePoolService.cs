using Cluster.Models.Options;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Cluster.Services;

public sealed record StoragePoolInfo(
    string Name,
    string Kind,
    string Path,
    IReadOnlyList<string> Contents,
    ulong? TotalBytes,
    ulong? AvailableBytes,
    bool Available);

// Aggregates managed directory storage pools and optionally probes LVM-Thin pools read-only.
public sealed class StoragePoolService(
    IOptions<ProvisioningOptions> provisioningOptions,
    IOptions<BackupOptions> backupOptions,
    IOptions<StorageOptions> storageOptions,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const int _commandTimeoutSeconds = 15;

    public async Task<IReadOnlyList<StoragePoolInfo>> ListPoolsAsync(CancellationToken cancellationToken)
    {
        List<StoragePoolInfo> pools =
        [
            InspectDirectoryPool("virtual-machines", provisioningOptions.Value.VirtualMachineDirectory, ["vm-disks"]),
            InspectDirectoryPool("images", provisioningOptions.Value.BaseImageDirectory, ["images"]),
            InspectDirectoryPool("isos", storageOptions.Value.IsoDirectory, ["iso"]),
            InspectDirectoryPool("backups", backupOptions.Value.BackupDirectory, ["backups"]),
        ];

        if (storageOptions.Value.EnableLvmThinDiscovery)
        {
            IReadOnlyList<StoragePoolInfo> lvmPools = await DiscoverLvmThinPoolsAsync(cancellationToken);
            pools.AddRange(lvmPools);
        }

        return pools;
    }

    internal static IReadOnlyList<StoragePoolInfo> ParseLvsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        List<StoragePoolInfo> result = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("report", out JsonElement reports) || reports.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (JsonElement report in reports.EnumerateArray())
        {
            if (!report.TryGetProperty("lv", out JsonElement lvs) || lvs.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement lv in lvs.EnumerateArray())
            {
                string attr = ReadString(lv, "lv_attr");
                if (!attr.StartsWith('t'))
                {
                    continue;
                }

                string vgName = ReadString(lv, "vg_name");
                string lvName = ReadString(lv, "lv_name");
                if (string.IsNullOrEmpty(vgName) || string.IsNullOrEmpty(lvName))
                {
                    continue;
                }

                ulong? totalBytes = TryParseBytes(ReadString(lv, "lv_size"));
                double? dataPercent = double.TryParse(ReadString(lv, "data_percent"), NumberStyles.Float, CultureInfo.InvariantCulture, out double pct)
                    ? pct
                    : null;
                ulong? availableBytes = totalBytes is { } total && dataPercent is >= 0 and <= 100
                    ? (ulong)Math.Round(total * (1.0 - (dataPercent.Value / 100.0)))
                    : null;
                result.Add(new StoragePoolInfo(
                    $"{vgName}/{lvName}",
                    "lvm-thin",
                    $"/dev/{vgName}/{lvName}",
                    ["vm-disks"],
                    totalBytes,
                    availableBytes,
                    Available: true));
            }
        }

        return result;
    }

    private static StoragePoolInfo InspectDirectoryPool(string name, string? rawPath, IReadOnlyList<string> contents)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return new StoragePoolInfo(name, "directory", string.Empty, contents, null, null, false);
        }

        string fullPath = Path.GetFullPath(rawPath);
        if (!Directory.Exists(fullPath))
        {
            return new StoragePoolInfo(name, "directory", fullPath, contents, null, null, false);
        }

        try
        {
            DriveInfo? drive = DriveInfo.GetDrives()
                .Where(item => item.IsReady)
                .OrderByDescending(item => item.RootDirectory.FullName.Length)
                .FirstOrDefault(item => fullPath.StartsWith(item.RootDirectory.FullName, StringComparison.Ordinal));
            if (drive is null)
            {
                return new StoragePoolInfo(name, "directory", fullPath, contents, null, null, true);
            }

            return new StoragePoolInfo(
                name,
                "directory",
                fullPath,
                contents,
                (ulong)Math.Max(0, drive.TotalSize),
                (ulong)Math.Max(0, drive.AvailableFreeSpace),
                true);
        }
        catch
        {
            return new StoragePoolInfo(name, "directory", fullPath, contents, null, null, true);
        }
    }

    private async Task<IReadOnlyList<StoragePoolInfo>> DiscoverLvmThinPoolsAsync(CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new("lvs")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in new[] { "--units", "B", "--nosuffix", "--reportformat", "json", "-o", "vg_name,lv_name,lv_attr,lv_size,data_percent" })
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            ExternalCommandResult output = runner is not null
                ? await runner(startInfo, cancellationToken)
                : await RunProcessAsync(startInfo, cancellationToken);
            if (output.ExitCode != 0)
            {
                return [];
            }

            return ParseLvsJson(output.StandardOutput);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;
    }

    private static ulong? TryParseBytes(string raw)
    {
        return ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : null;
    }

    private static async Task<ExternalCommandResult> RunProcessAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start lvs.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            throw;
        }

        return new ExternalCommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }
}

using Cluster.Interface;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmSnapshotInfo(
    string Name,
    string Description,
    string State,
    long CreatedAtUnixSeconds,
    bool IsCurrent,
    string ParentName);

public sealed record VmSnapshotListResult(
    string Name,
    string Uuid,
    IReadOnlyList<VmSnapshotInfo> Snapshots);

public sealed record VmSnapshotMutationResult(
    string Name,
    string Uuid,
    VmSnapshotInfo Snapshot);

public sealed record ExternalCommandResult(int ExitCode, string StandardOutput, string StandardError);

// Manages libvirt domain snapshots for natively managed virtual machines.
// All commands use ArgumentList without a shell and run under the per-VM lock.
public sealed class VmSnapshotService(
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    IOptions<Models.Options.LibvirtOptions> libvirtOptions,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const int _commandTimeoutSeconds = 120;
    private static readonly Regex _snapshotNamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<VmSnapshotListResult> ListAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, token);
                IReadOnlyList<VmSnapshotInfo> snapshots = await ReadSnapshotsAsync(canonicalUuid, token);
                return new VmSnapshotListResult(vm.Name, vm.Uuid, snapshots);
            },
            cancellationToken);
    }

    public async Task<VmSnapshotMutationResult> CreateAsync(string name, string expectedUuid, string snapshotName, string description, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateSnapshotName(snapshotName);
        string sanitizedDescription = ValidateDescription(description);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                IReadOnlyList<VmSnapshotInfo> existing = await ReadSnapshotsAsync(canonicalUuid, token);
                if (existing.Any(item => string.Equals(item.Name, snapshotName, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException($"Snapshot '{snapshotName}' already exists.");
                }

                List<string> args =
                [
                    "-c",
                    libvirtOptions.Value.Uri,
                    "snapshot-create-as",
                    "--domain",
                    canonicalUuid,
                    "--name",
                    snapshotName,
                ];
                if (!string.IsNullOrEmpty(sanitizedDescription))
                {
                    args.Add("--description");
                    args.Add(sanitizedDescription);
                }

                ExternalCommandResult result = await RunVirshAsync(args, token);
                if (result.ExitCode != 0)
                {
                    throw new VirshCommandException(result.ExitCode, "Failed to create virtual machine snapshot.");
                }

                VmSnapshotInfo created = await ReadSingleSnapshotAsync(canonicalUuid, snapshotName, snapshotName, token);
                return new VmSnapshotMutationResult(vm.Name, vm.Uuid, created);
            },
            cancellationToken);
    }

    public async Task<VmSnapshotMutationResult> RevertAsync(string name, string expectedUuid, string snapshotName, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateSnapshotName(snapshotName);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                ExternalCommandResult result = await RunVirshAsync(
                    ["-c", libvirtOptions.Value.Uri, "snapshot-revert", "--domain", canonicalUuid, "--snapshotname", snapshotName],
                    token);
                if (result.ExitCode != 0)
                {
                    throw new VirshCommandException(result.ExitCode, "Failed to revert virtual machine snapshot.");
                }

                VmSnapshotInfo reverted = await ReadSingleSnapshotAsync(canonicalUuid, snapshotName, snapshotName, token);
                return new VmSnapshotMutationResult(vm.Name, vm.Uuid, reverted);
            },
            cancellationToken);
    }

    public async Task DeleteAsync(string name, string expectedUuid, string snapshotName, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateSnapshotName(snapshotName);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        await lockManager.RunAsync(
            name,
            async token =>
            {
                await RequireFullMutableVmAsync(name, canonicalUuid, token);
                ExternalCommandResult result = await RunVirshAsync(
                    ["-c", libvirtOptions.Value.Uri, "snapshot-delete", "--domain", canonicalUuid, "--snapshotname", snapshotName],
                    token);
                if (result.ExitCode != 0)
                {
                    throw new VirshCommandException(result.ExitCode, "Failed to delete virtual machine snapshot.");
                }

                return true;
            },
            cancellationToken);
    }

    internal static void ValidateSnapshotName(string snapshotName)
    {
        if (string.IsNullOrWhiteSpace(snapshotName) || !_snapshotNamePattern.IsMatch(snapshotName))
        {
            throw new ArgumentException("Snapshot name is invalid.", nameof(snapshotName));
        }
    }

    internal static string ValidateDescription(string? description)
    {
        string value = (description ?? string.Empty).Trim();
        if (value.Length > 256 || value.Any(char.IsControl))
        {
            throw new ArgumentException("Snapshot description must be at most 256 characters without control characters.", nameof(description));
        }

        return value;
    }

    internal static VmSnapshotInfo ParseSnapshotXml(string xml, string? currentSnapshotName)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using StringReader stringReader = new(xml);
        using XmlReader xmlReader = XmlReader.Create(stringReader, settings);
        XDocument document = XDocument.Load(xmlReader);
        XElement root = document.Root ?? throw new InvalidOperationException("Snapshot XML is missing root element.");
        if (root.Name.LocalName != "domainsnapshot")
        {
            throw new InvalidOperationException("Snapshot XML does not represent a domain snapshot.");
        }

        string name = root.Element("name")?.Value.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name) || !_snapshotNamePattern.IsMatch(name))
        {
            throw new InvalidOperationException("Snapshot XML contains an invalid snapshot name.");
        }

        string description = root.Element("description")?.Value.Trim() ?? string.Empty;
        if (description.Length > 256)
        {
            description = description[..256];
        }

        string state = root.Element("state")?.Value.Trim() ?? string.Empty;
        string creationTimeRaw = root.Element("creationTime")?.Value.Trim() ?? string.Empty;
        long createdAt = long.TryParse(creationTimeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : 0;
        string parentName = root.Element("parent")?.Element("name")?.Value.Trim() ?? string.Empty;
        bool isCurrent = !string.IsNullOrEmpty(currentSnapshotName)
            && string.Equals(currentSnapshotName, name, StringComparison.Ordinal);

        return new VmSnapshotInfo(name, description, state, createdAt, isCurrent, parentName);
    }

    private async Task<VirshVirtualMachine> RequireManagedVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match.");
        }

        return vm;
    }

    private async Task<VirshVirtualMachine> RequireFullMutableVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, cancellationToken);
        VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, cancellationToken);
        if (ownership != VirtualMachineOwnership.Full)
        {
            throw new InvalidOperationException("Only natively managed virtual machines support snapshot mutations.");
        }

        VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, cancellationToken);
        if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
        {
            throw new InvalidOperationException("Template virtual machines cannot be mutated with snapshots.");
        }

        return vm;
    }

    private async Task<IReadOnlyList<VmSnapshotInfo>> ReadSnapshotsAsync(string canonicalUuid, CancellationToken cancellationToken)
    {
        ExternalCommandResult listResult = await RunVirshAsync(
            ["-c", libvirtOptions.Value.Uri, "snapshot-list", "--domain", canonicalUuid, "--name"],
            cancellationToken);
        if (listResult.ExitCode != 0)
        {
            throw new VirshCommandException(listResult.ExitCode, "Failed to list virtual machine snapshots.");
        }

        string[] names = listResult.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => _snapshotNamePattern.IsMatch(item))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0)
        {
            return [];
        }

        string? currentName = await TryGetCurrentSnapshotNameAsync(canonicalUuid, cancellationToken);
        List<VmSnapshotInfo> entries = new(names.Length);
        foreach (string snapshotName in names)
        {
            VmSnapshotInfo entry = await ReadSingleSnapshotAsync(canonicalUuid, snapshotName, currentName, cancellationToken);
            entries.Add(entry);
        }

        return entries
            .OrderByDescending(item => item.CreatedAtUnixSeconds)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<string?> TryGetCurrentSnapshotNameAsync(string canonicalUuid, CancellationToken cancellationToken)
    {
        ExternalCommandResult currentResult = await RunVirshAsync(
            ["-c", libvirtOptions.Value.Uri, "snapshot-current", "--domain", canonicalUuid, "--name"],
            cancellationToken);
        if (currentResult.ExitCode != 0)
        {
            return null;
        }

        string value = currentResult.StandardOutput.Trim();
        return _snapshotNamePattern.IsMatch(value) ? value : null;
    }

    private async Task<VmSnapshotInfo> ReadSingleSnapshotAsync(string canonicalUuid, string snapshotName, string? currentName, CancellationToken cancellationToken)
    {
        ExternalCommandResult dumpResult = await RunVirshAsync(
            ["-c", libvirtOptions.Value.Uri, "snapshot-dumpxml", "--domain", canonicalUuid, "--snapshotname", snapshotName],
            cancellationToken);
        if (dumpResult.ExitCode != 0)
        {
            throw new VirshCommandException(dumpResult.ExitCode, "Failed to inspect virtual machine snapshot.");
        }

        return ParseSnapshotXml(dumpResult.StandardOutput, currentName);
    }

    private async Task<ExternalCommandResult> RunVirshAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new("virsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (runner is not null)
        {
            return await runner(startInfo, cancellationToken);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start virsh.");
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

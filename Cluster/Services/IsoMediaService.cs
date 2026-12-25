using Cluster.Interface;
using Cluster.Models.Options;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record IsoImageInfo(string FileName, long SizeBytes, long ModifiedAtUnixSeconds);

public sealed record IsoListResult(string Directory, IReadOnlyList<IsoImageInfo> Images);

public sealed record VmMediaStateResult(
    string Name,
    string Uuid,
    string TargetDevice,
    string MountedIsoFileName,
    bool PersistentApplied,
    bool LiveApplied);

// Scans the managed ISO directory and mounts/ejects ISO images on dedicated target sdc.
// Using sdc keeps cloud-init seeds and rescue mode (sdb) isolated.
public sealed class IsoMediaService(
    IOptions<StorageOptions> storageOptions,
    IOptions<ProvisioningOptions> provisioningOptions,
    IOptions<LibvirtOptions> libvirtOptions,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    public const string MediaTargetDevice = "sdc";
    private const int _commandTimeoutSeconds = 30;
    private static readonly Regex _isoFileNamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,120}\\.iso$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public Task<IsoListResult> ListIsosAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string baseDir = GetIsoBaseRoot();
        if (!Directory.Exists(baseDir))
        {
            return Task.FromResult(new IsoListResult(baseDir, []));
        }

        EnsureNotReparseDirectory(baseDir);
        List<IsoImageInfo> items = [];
        foreach (string path in Directory.EnumerateFiles(baseDir))
        {
            string fileName = Path.GetFileName(path);
            if (!_isoFileNamePattern.IsMatch(fileName))
            {
                continue;
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
                {
                    continue;
                }

                FileInfo info = new(path);
                items.Add(new IsoImageInfo(fileName, info.Length, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds()));
            }
            catch (IOException)
            {
                // Skip unreadable entries.
            }
        }

        IsoImageInfo[] ordered = items.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
        return Task.FromResult(new IsoListResult(baseDir, ordered));
    }

    public async Task<VmMediaStateResult> GetMediaAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string mounted = ReadMountedIsoFileName(inactive.Xml, GetIsoBaseRoot());
                return new VmMediaStateResult(vm.Name, vm.Uuid, MediaTargetDevice, mounted, PersistentApplied: true, LiveApplied: false);
            },
            cancellationToken);
    }

    public async Task<VmMediaStateResult> MountIsoAsync(string name, string expectedUuid, string isoFileName, bool applyLive, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string isoPath = ResolveVerifiedIsoPath(isoFileName);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = UpsertMediaCdromXml(inactive.Xml, isoPath);
                await DefineDomainXmlAsync(name, updatedXml, token);

                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string actualIso = ReadMountedIsoFileName(verified.Xml, GetIsoBaseRoot());
                if (!string.Equals(actualIso, Path.GetFileName(isoPath), StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Mounted ISO could not be confirmed after define.");
                }

                bool liveApplied = false;
                if (applyLive && vm.State == VirshVirtualMachineState.Running)
                {
                    liveApplied = await TryChangeMediaLiveAsync(canonicalUuid, isoPath, eject: false, token);
                }

                return new VmMediaStateResult(vm.Name, vm.Uuid, MediaTargetDevice, actualIso, PersistentApplied: true, LiveApplied: liveApplied);
            },
            cancellationToken);
    }

    public async Task<VmMediaStateResult> EjectIsoAsync(string name, string expectedUuid, bool applyLive, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string updatedXml = UpsertMediaCdromXml(inactive.Xml, isoPath: null);
                await DefineDomainXmlAsync(name, updatedXml, token);

                bool liveApplied = false;
                if (applyLive && vm.State == VirshVirtualMachineState.Running)
                {
                    liveApplied = await TryChangeMediaLiveAsync(canonicalUuid, isoPath: null, eject: true, token);
                }

                return new VmMediaStateResult(vm.Name, vm.Uuid, MediaTargetDevice, string.Empty, PersistentApplied: true, LiveApplied: liveApplied);
            },
            cancellationToken);
    }

    internal static string UpsertMediaCdromXml(string xml, string? isoPath)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement root = doc.Root ?? throw new InvalidOperationException("Domain XML is missing root element.");
        XElement devices = root.Element("devices") ?? AddChild(root, "devices");

        XElement? existing = devices.Elements("disk").FirstOrDefault(disk =>
            string.Equals(disk.Element("target")?.Attribute("dev")?.Value, MediaTargetDevice, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (string.IsNullOrEmpty(isoPath))
            {
                existing.Remove();
                return doc.ToString(SaveOptions.DisableFormatting);
            }

            XElement? source = existing.Element("source");
            if (source is null)
            {
                existing.AddFirst(new XElement("source", new XAttribute("file", isoPath)));
            }
            else
            {
                source.SetAttributeValue("file", isoPath);
            }

            return doc.ToString(SaveOptions.DisableFormatting);
        }

        if (string.IsNullOrEmpty(isoPath))
        {
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        XElement cdrom = new(
            "disk",
            new XAttribute("type", "file"),
            new XAttribute("device", "cdrom"),
            new XElement("driver", new XAttribute("name", "qemu"), new XAttribute("type", "raw")),
            new XElement("source", new XAttribute("file", isoPath)),
            new XElement("target", new XAttribute("dev", MediaTargetDevice), new XAttribute("bus", "sata")),
            new XElement("readonly"));
        devices.Add(cdrom);
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    internal static string ReadMountedIsoFileName(string xml, string isoBaseDir)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement? disk = doc.Root?.Element("devices")?.Elements("disk").FirstOrDefault(item =>
            string.Equals(item.Attribute("device")?.Value, "cdrom", StringComparison.Ordinal)
            && string.Equals(item.Element("target")?.Attribute("dev")?.Value, MediaTargetDevice, StringComparison.Ordinal));
        string? file = disk?.Element("source")?.Attribute("file")?.Value;
        if (string.IsNullOrWhiteSpace(file))
        {
            return string.Empty;
        }

        string fullFile = Path.GetFullPath(file);
        string prefix = Path.GetFullPath(isoBaseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullFile.StartsWith(prefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return Path.GetFileName(fullFile);
    }

    private string ResolveVerifiedIsoPath(string fileName)
    {
        string trimmed = (fileName ?? string.Empty).Trim();
        if (!_isoFileNamePattern.IsMatch(trimmed))
        {
            throw new ArgumentException("ISO file name is invalid.", nameof(fileName));
        }

        string baseDir = GetIsoBaseRoot();
        EnsureNotReparseDirectory(baseDir);
        string fullPath = Path.GetFullPath(Path.Combine(baseDir, trimmed));
        string prefix = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.Ordinal) || !File.Exists(fullPath))
        {
            throw new InvalidOperationException("ISO image does not exist within the managed ISO directory.");
        }

        FileAttributes attributes = File.GetAttributes(fullPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            throw new InvalidOperationException("ISO image must be a regular non-symlink file.");
        }

        return fullPath;
    }

    private string GetIsoBaseRoot()
    {
        string raw = storageOptions.Value.IsoDirectory;
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException("Storage ISO directory is not configured.");
        }

        return Path.GetFullPath(raw);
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
            throw new InvalidOperationException("Only natively managed virtual machines support managed ISO mounting.");
        }

        return vm;
    }

    private async Task DefineDomainXmlAsync(string name, string xml, CancellationToken cancellationToken)
    {
        string vmBase = Path.GetFullPath(provisioningOptions.Value.VirtualMachineDirectory);
        string vmDir = Path.GetFullPath(Path.Combine(vmBase, name));
        string staging = Path.Combine(vmDir, $".media-update-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(staging, xml, new UTF8Encoding(false), cancellationToken);
        try
        {
            await virshClient.DefineAsync(staging, cancellationToken);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    private async Task<bool> TryChangeMediaLiveAsync(string canonicalUuid, string? isoPath, bool eject, CancellationToken cancellationToken)
    {
        List<string> args = ["-c", libvirtOptions.Value.Uri, "change-media", canonicalUuid, MediaTargetDevice];
        if (eject)
        {
            args.Add("--eject");
        }
        else if (!string.IsNullOrEmpty(isoPath))
        {
            args.Add(isoPath);
            args.Add("--update");
        }

        args.Add("--live");
        ProcessStartInfo startInfo = new("virsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            ExternalCommandResult result = runner is not null
                ? await runner(startInfo, cancellationToken)
                : await RunProcessAsync(startInfo, cancellationToken);
            return result.ExitCode == 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }

    private static void EnsureNotReparseDirectory(string dir)
    {
        if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("ISO directory must not be a symlink or reparse point.");
        }
    }

    private static XDocument LoadSecureXml(string xml)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using StringReader reader = new(xml);
        using XmlReader xmlReader = XmlReader.Create(reader, settings);
        return XDocument.Load(xmlReader);
    }

    private static XElement AddChild(XElement parent, string name)
    {
        XElement child = new(name);
        parent.Add(child);
        return child;
    }

    private static async Task<ExternalCommandResult> RunProcessAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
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

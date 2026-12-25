using Cluster.Interface;
using Cluster.Models.Options;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmDataDiskInfo(
    string TargetDevice,
    string DiskId,
    string FileName,
    ulong VirtualSizeBytes,
    ulong PhysicalSizeBytes,
    string Format,
    bool Managed,
    bool CanResize);

public sealed record VmDataDiskListResult(string Name, string Uuid, IReadOnlyList<VmDataDiskInfo> Disks);

public sealed record VmDataDiskMutationResult(string Name, string Uuid, VmDataDiskInfo Disk);

// Manages additional virtio qcow2 data disks (vdb..vdz) for natively managed virtual machines.
// System disk (vda) is explicitly excluded; growth-only resizing and exact-file deletion are enforced.
public sealed class VmDataDiskService(
    IOptions<StorageOptions> storageOptions,
    IOptions<ProvisioningOptions> provisioningOptions,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const int _commandTimeoutSeconds = 120;
    private const string _dataDiskPrefix = "data-";
    private const ulong _bytesPerGiB = 1024UL * 1024UL * 1024UL;
    private static readonly Regex _diskIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _targetPattern = new("^vd[b-z]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<VmDataDiskListResult> ListAsync(string name, string expectedUuid, CancellationToken cancellationToken)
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
                string vmDir = GetVmDirectory(name);
                IReadOnlyList<VmDataDiskInfo> disks = await InspectDataDisksAsync(inactive.Xml, vmDir, token);
                return new VmDataDiskListResult(vm.Name, vm.Uuid, disks);
            },
            cancellationToken);
    }

    public async Task<VmDataDiskMutationResult> CreateAndAttachAsync(string name, string expectedUuid, string diskId, ulong sizeGiB, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateDiskId(diskId);
        uint maxGiB = Math.Clamp(storageOptions.Value.MaxDataDiskGiB, 1U, 65536U);
        if (sizeGiB == 0 || sizeGiB > maxGiB)
        {
            throw new ArgumentException($"Data disk size must be between 1 and {maxGiB} GiB.", nameof(sizeGiB));
        }

        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");
        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                string vmDir = RequireVerifiedVmDirectory(name, canonicalUuid);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
                {
                    throw new InvalidOperationException("Template virtual machines cannot attach new data disks.");
                }

                string[] existingTargets = ReadDiskTargets(inactive.Xml);
                int maxDisks = Math.Clamp(storageOptions.Value.MaxDataDisksPerVm, 1, 20);
                int existingDataCount = existingTargets.Count(target => _targetPattern.IsMatch(target));
                if (existingDataCount >= maxDisks)
                {
                    throw new InvalidOperationException($"Maximum data disk count ({maxDisks}) reached.");
                }

                string targetDevice = AllocateNextTarget(existingTargets);
                string fileName = $"{_dataDiskPrefix}{diskId}.qcow2";
                string diskPath = Path.Combine(vmDir, fileName);
                if (File.Exists(diskPath))
                {
                    throw new InvalidOperationException($"Data disk file '{fileName}' already exists.");
                }

                ExternalCommandResult createResult = await RunQemuImgAsync(["create", "-f", "qcow2", diskPath, $"{sizeGiB}G"], token);
                if (createResult.ExitCode != 0)
                {
                    throw new InvalidOperationException("Failed to create data disk image.");
                }

                try
                {
                    string updatedXml = AddDataDiskXml(inactive.Xml, diskPath, targetDevice);
                    await DefineDomainXmlAsync(vmDir, updatedXml, token);

                    ulong sizeBytes = checked(sizeGiB * _bytesPerGiB);
                    long physicalBytes = File.Exists(diskPath) ? new FileInfo(diskPath).Length : 0;
                    VmDataDiskInfo info = new(targetDevice, diskId, fileName, sizeBytes, (ulong)Math.Max(0, physicalBytes), "qcow2", Managed: true, CanResize: true);
                    return new VmDataDiskMutationResult(vm.Name, vm.Uuid, info);
                }
                catch
                {
                    if (File.Exists(diskPath))
                    {
                        File.Delete(diskPath);
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public async Task<VmDataDiskMutationResult> ResizeAsync(string name, string expectedUuid, string targetDevice, ulong sizeGiB, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateDataTarget(targetDevice);
        uint maxGiB = Math.Clamp(storageOptions.Value.MaxDataDiskGiB, 1U, 65536U);
        if (sizeGiB == 0 || sizeGiB > maxGiB)
        {
            throw new ArgumentException($"Data disk size must be between 1 and {maxGiB} GiB.", nameof(sizeGiB));
        }

        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");
        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                string vmDir = RequireVerifiedVmDirectory(name, canonicalUuid);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
                {
                    throw new InvalidOperationException("Template virtual machines cannot resize data disks.");
                }

                string diskPath = ResolveAttachedManagedDiskPath(inactive.Xml, vmDir, targetDevice);
                ulong currentBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(diskPath, token);
                ulong targetBytes = checked(sizeGiB * _bytesPerGiB);
                if (targetBytes <= currentBytes)
                {
                    throw new InvalidOperationException("Data disks can only be grown to a larger capacity.");
                }

                if (vm.State == VirshVirtualMachineState.Shutoff)
                {
                    await virshClient.ResizeDiskImageAsync(diskPath, targetBytes, token);
                }
                else
                {
                    await virshClient.ResizeBlockDeviceAsync(name, targetDevice, targetBytes, token);
                }

                string fileName = Path.GetFileName(diskPath);
                string diskId = ExtractDiskId(fileName);
                long physicalBytes = File.Exists(diskPath) ? new FileInfo(diskPath).Length : 0;
                VmDataDiskInfo info = new(targetDevice, diskId, fileName, targetBytes, (ulong)Math.Max(0, physicalBytes), "qcow2", Managed: true, CanResize: true);
                return new VmDataDiskMutationResult(vm.Name, vm.Uuid, info);
            },
            cancellationToken);
    }

    public async Task DetachAsync(string name, string expectedUuid, string targetDevice, bool deleteFile, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateDataTarget(targetDevice);
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullMutableVmAsync(name, canonicalUuid, token);
                string vmDir = RequireVerifiedVmDirectory(name, canonicalUuid);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (deleteFile && vm.State != VirshVirtualMachineState.Shutoff)
                {
                    throw new InvalidOperationException("Virtual machine must be shut off before deleting a detached data disk file.");
                }

                string diskPath = ResolveAttachedManagedDiskPath(inactive.Xml, vmDir, targetDevice);
                string updatedXml = RemoveDataDiskXml(inactive.Xml, targetDevice);
                await DefineDomainXmlAsync(vmDir, updatedXml, token);

                if (deleteFile && File.Exists(diskPath))
                {
                    EnsureRegularNonReparseFile(diskPath);
                    File.Delete(diskPath);
                }

                return true;
            },
            cancellationToken);
    }

    internal static string AllocateNextTarget(IReadOnlyCollection<string> existingTargets)
    {
        HashSet<string> used = new(existingTargets, StringComparer.Ordinal);
        for (char letter = 'b'; letter <= 'z'; letter++)
        {
            string candidate = $"vd{letter}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No available virtio data disk target device remains (vdb..vdz).");
    }

    internal static string AddDataDiskXml(string xml, string diskPath, string targetDevice)
    {
        ValidateDataTarget(targetDevice);
        XDocument doc = LoadSecureXml(xml);
        XElement root = doc.Root ?? throw new InvalidOperationException("Domain XML is missing root element.");
        XElement devices = root.Element("devices") ?? AddChild(root, "devices");
        if (devices.Elements("disk").Any(item => string.Equals(item.Element("target")?.Attribute("dev")?.Value, targetDevice, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"Disk target '{targetDevice}' is already in use.");
        }

        XElement disk = new(
            "disk",
            new XAttribute("type", "file"),
            new XAttribute("device", "disk"),
            new XElement("driver", new XAttribute("name", "qemu"), new XAttribute("type", "qcow2")),
            new XElement("source", new XAttribute("file", diskPath)),
            new XElement("target", new XAttribute("dev", targetDevice), new XAttribute("bus", "virtio")));
        devices.Add(disk);
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    internal static string RemoveDataDiskXml(string xml, string targetDevice)
    {
        ValidateDataTarget(targetDevice);
        XDocument doc = LoadSecureXml(xml);
        XElement? disk = doc.Root?.Element("devices")?.Elements("disk").FirstOrDefault(item =>
            string.Equals(item.Attribute("device")?.Value, "disk", StringComparison.Ordinal)
            && string.Equals(item.Element("target")?.Attribute("dev")?.Value, targetDevice, StringComparison.Ordinal));
        if (disk is null)
        {
            throw new InvalidOperationException($"Data disk target '{targetDevice}' was not found.");
        }

        disk.Remove();
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    private async Task<IReadOnlyList<VmDataDiskInfo>> InspectDataDisksAsync(string xml, string vmDir, CancellationToken cancellationToken)
    {
        XDocument doc = LoadSecureXml(xml);
        string vmPrefix = vmDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        List<VmDataDiskInfo> result = [];
        foreach (XElement disk in doc.Root?.Element("devices")?.Elements("disk") ?? [])
        {
            if (!string.Equals(disk.Attribute("device")?.Value, "disk", StringComparison.Ordinal))
            {
                continue;
            }

            string target = disk.Element("target")?.Attribute("dev")?.Value ?? string.Empty;
            if (!_targetPattern.IsMatch(target))
            {
                continue;
            }

            string sourceFile = disk.Element("source")?.Attribute("file")?.Value ?? string.Empty;
            string format = disk.Element("driver")?.Attribute("type")?.Value ?? "unknown";
            string fileName = string.IsNullOrEmpty(sourceFile) ? string.Empty : Path.GetFileName(sourceFile);
            bool managed = !string.IsNullOrEmpty(sourceFile)
                && Path.GetFullPath(sourceFile).StartsWith(vmPrefix, StringComparison.Ordinal)
                && fileName.StartsWith(_dataDiskPrefix, StringComparison.Ordinal)
                && fileName.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase);

            ulong virtualBytes = 0;
            ulong physicalBytes = 0;
            if (managed && File.Exists(sourceFile))
            {
                physicalBytes = (ulong)Math.Max(0, new FileInfo(sourceFile).Length);
                try
                {
                    virtualBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(sourceFile, cancellationToken);
                }
                catch
                {
                    virtualBytes = 0;
                }
            }

            result.Add(new VmDataDiskInfo(target, ExtractDiskId(fileName), fileName, virtualBytes, physicalBytes, format, managed, CanResize: managed && string.Equals(format, "qcow2", StringComparison.OrdinalIgnoreCase)));
        }

        return result.OrderBy(item => item.TargetDevice, StringComparer.Ordinal).ToArray();
    }

    private static string[] ReadDiskTargets(string xml)
    {
        XDocument doc = LoadSecureXml(xml);
        return (doc.Root?.Element("devices")?.Elements("disk") ?? [])
            .Select(item => item.Element("target")?.Attribute("dev")?.Value ?? string.Empty)
            .Where(item => !string.IsNullOrEmpty(item))
            .ToArray();
    }

    private string ResolveAttachedManagedDiskPath(string xml, string vmDir, string targetDevice)
    {
        XDocument doc = LoadSecureXml(xml);
        XElement? disk = doc.Root?.Element("devices")?.Elements("disk").FirstOrDefault(item =>
            string.Equals(item.Attribute("device")?.Value, "disk", StringComparison.Ordinal)
            && string.Equals(item.Element("target")?.Attribute("dev")?.Value, targetDevice, StringComparison.Ordinal));
        string? file = disk?.Element("source")?.Attribute("file")?.Value;
        if (string.IsNullOrWhiteSpace(file))
        {
            throw new InvalidOperationException($"Data disk target '{targetDevice}' was not found.");
        }

        string fullPath = Path.GetFullPath(file);
        string prefix = vmDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fileName = Path.GetFileName(fullPath);
        if (!fullPath.StartsWith(prefix, StringComparison.Ordinal)
            || !fileName.StartsWith(_dataDiskPrefix, StringComparison.Ordinal)
            || !fileName.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only managed data disk files inside the VM directory can be modified.");
        }

        if (File.Exists(fullPath))
        {
            EnsureRegularNonReparseFile(fullPath);
        }

        return fullPath;
    }

    private static string ExtractDiskId(string fileName)
    {
        if (fileName.StartsWith(_dataDiskPrefix, StringComparison.Ordinal) && fileName.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
        {
            return fileName[_dataDiskPrefix.Length..^6];
        }

        return fileName;
    }

    private static void ValidateDiskId(string diskId)
    {
        if (string.IsNullOrWhiteSpace(diskId) || !_diskIdPattern.IsMatch(diskId))
        {
            throw new ArgumentException("Data disk ID is invalid.", nameof(diskId));
        }
    }

    private static void ValidateDataTarget(string targetDevice)
    {
        if (string.IsNullOrWhiteSpace(targetDevice) || !_targetPattern.IsMatch(targetDevice))
        {
            throw new ArgumentException("Data disk target must be between vdb and vdz.", nameof(targetDevice));
        }
    }

    private string GetVmDirectory(string name)
    {
        string vmBase = Path.GetFullPath(provisioningOptions.Value.VirtualMachineDirectory);
        string vmDir = Path.GetFullPath(Path.Combine(vmBase, name));
        string prefix = vmBase.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!vmDir.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Virtual machine storage path escapes managed root.");
        }

        return vmDir;
    }

    private string RequireVerifiedVmDirectory(string name, string canonicalUuid)
    {
        string vmDir = GetVmDirectory(name);
        if (!Directory.Exists(vmDir) || (File.GetAttributes(vmDir) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Managed virtual machine directory is missing or unsafe.");
        }

        string markerPath = Path.Combine(vmDir, VirtualMachineProvisioner.ManagedMarkerFileName);
        if (!File.Exists(markerPath))
        {
            throw new InvalidOperationException("Managed virtual machine marker is missing.");
        }

        EnsureRegularNonReparseFile(markerPath);
        string recorded = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
        if (!string.Equals(recorded, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Managed virtual machine marker does not match UUID.");
        }

        return vmDir;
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
            throw new InvalidOperationException("Only natively managed virtual machines support managed data disks.");
        }

        return vm;
    }

    private async Task DefineDomainXmlAsync(string vmDir, string xml, CancellationToken cancellationToken)
    {
        string staging = Path.Combine(vmDir, $".disk-update-{Guid.NewGuid():N}.xml");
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

    private static void EnsureRegularNonReparseFile(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            throw new InvalidOperationException("Data disk file must be a regular non-symlink file.");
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

    private async Task<ExternalCommandResult> RunQemuImgAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new("qemu-img")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (runner is not null)
        {
            return await runner(startInfo, cancellationToken);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start qemu-img.");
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

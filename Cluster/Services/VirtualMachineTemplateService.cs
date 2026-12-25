using Cluster.Interface;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record VmTemplateResult(string Name, string Uuid, bool IsTemplate, string MarkedAtUtc);

public sealed record CloneVmCommand(
    string SourceName,
    string SourceExpectedUuid,
    string TargetName,
    bool Linked,
    string BridgeName,
    string MacAddress,
    ulong MemoryMiB,
    uint VirtualCpuCount,
    CloudInitConfiguration CloudInit,
    bool Start);

public sealed record VmHardwareOptionsResult(
    string Name,
    string Uuid,
    string Revision,
    IReadOnlyList<string> BootOrder,
    string MachineType,
    string Bios,
    string CpuMode,
    string CpuModel,
    bool IsTemplate,
    bool ConfigOnly);

public sealed record VmCloudInitUpdateResult(
    string Name,
    string Uuid,
    string UserName,
    string Ipv4Address,
    string NetworkSha256);

// Coordinates template conversion, full/linked clones, hardware options, and Cloud-Init seed updates.
public sealed class VirtualMachineTemplateService(
    IOptions<Models.Options.ProvisioningOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager)
{
    public async Task<VmTemplateResult> ConvertToTemplateAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(name, token)
                    ?? throw new VirtualMachineNotFoundException(name);
                if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The virtual machine UUID does not match.");
                }

                VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, token);
                if (ownership != VirtualMachineOwnership.Full)
                {
                    throw new InvalidOperationException("Only natively managed virtual machines can be converted to templates.");
                }

                if (vm.State != VirshVirtualMachineState.Shutoff)
                {
                    throw new InvalidOperationException("Virtual machine must be shut off before converting to a template.");
                }

                if (await virshClient.HasDomainSnapshotsAsync(canonicalUuid, token))
                {
                    throw new InvalidOperationException("Virtual machine snapshots prevent converting to a template.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                VmTemplateState existing = VmTemplateMetadata.Read(inactive.Xml, canonicalUuid);
                if (existing.IsTemplate)
                {
                    return new VmTemplateResult(vm.Name, vm.Uuid, true, existing.MarkedAtUtc);
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                string updatedXml = VmTemplateMetadata.Mark(inactive.Xml, vm.Name, vm.Uuid, now);
                await DefineXmlAsync(updatedXml, token);

                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                VmTemplateState after = VmTemplateMetadata.Read(verified.Xml, canonicalUuid);
                if (!after.IsTemplate)
                {
                    throw new InvalidOperationException("Template metadata could not be confirmed after define.");
                }

                return new VmTemplateResult(vm.Name, vm.Uuid, true, after.MarkedAtUtc);
            },
            cancellationToken);
    }

    public async Task<VirshVirtualMachine> CloneAsync(CloneVmCommand command, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(command.SourceName);
        VirtualMachineProvisioner.ValidateName(command.TargetName);
        ProvisioningIdentity.RequireUuid(command.SourceExpectedUuid, nameof(command.SourceExpectedUuid));
        if (string.Equals(command.SourceName, command.TargetName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Target name must differ from source name.", nameof(command));
        }

        string sourceUuid = Guid.Parse(command.SourceExpectedUuid).ToString("D");

        // Acquire locks in deterministic name order to avoid deadlocks.
        string[] lockOrder = [command.SourceName, command.TargetName];
        Array.Sort(lockOrder, StringComparer.OrdinalIgnoreCase);

        return await lockManager.RunAsync(
            lockOrder[0],
            token0 => lockManager.RunAsync(
                lockOrder[1],
                async token =>
                {
                    await VirtualMachineProvisioner.ProvisionLock.WaitAsync(token);
                    try
                    {
                        return await CloneLockedAsync(command, sourceUuid, token);
                    }
                    finally
                    {
                        VirtualMachineProvisioner.ProvisionLock.Release();
                    }
                },
                token0),
            cancellationToken);
    }

    public async Task<VmHardwareOptionsResult> GetHardwareOptionsAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedDomainAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                VmHardwareOptionsSnapshot snapshot = VmHardwareOptionsXml.Read(inactive.Xml, vm.Name, vm.Uuid);
                return new VmHardwareOptionsResult(
                    vm.Name,
                    vm.Uuid,
                    snapshot.Revision,
                    snapshot.BootOrder,
                    snapshot.MachineType,
                    snapshot.Bios,
                    snapshot.CpuMode,
                    snapshot.CpuModel,
                    snapshot.IsTemplate,
                    vm.ConfigOnly);
            },
            cancellationToken);
    }

    public async Task<VmHardwareOptionsResult> UpdateHardwareOptionsAsync(
        string name,
        string expectedUuid,
        VmHardwareOptionsUpdate update,
        CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedDomainAsync(name, canonicalUuid, token);
                if (vm.ConfigOnly)
                {
                    throw new InvalidOperationException("Hardware options cannot be changed for configuration-only adopted virtual machines.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                string varsPath = Path.Combine(GetManagedVmDirectory(name), "OVMF_VARS.fd");
                Models.Options.ProvisioningOptions cfg = options.Value;
                string updatedXml = VmHardwareOptionsXml.Apply(
                    inactive.Xml,
                    vm.Name,
                    vm.Uuid,
                    update,
                    cfg.OvmfCodePath,
                    cfg.OvmfVarsTemplatePath,
                    File.Exists(varsPath) ? varsPath : null);
                await DefineXmlAsync(updatedXml, token);

                VirshDomainXml verified = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                VmHardwareOptionsSnapshot snapshot = VmHardwareOptionsXml.Read(verified.Xml, vm.Name, vm.Uuid);
                return new VmHardwareOptionsResult(
                    vm.Name,
                    vm.Uuid,
                    snapshot.Revision,
                    snapshot.BootOrder,
                    snapshot.MachineType,
                    snapshot.Bios,
                    snapshot.CpuMode,
                    snapshot.CpuModel,
                    snapshot.IsTemplate,
                    vm.ConfigOnly);
            },
            cancellationToken);
    }

    public async Task<VmCloudInitUpdateResult> UpdateCloudInitAsync(
        string name,
        string expectedUuid,
        CloudInitConfiguration cloudInit,
        CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedDomainAsync(name, canonicalUuid, token);
                VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, token);
                if (ownership != VirtualMachineOwnership.Full)
                {
                    throw new InvalidOperationException("Cloud-Init editing is supported only for natively managed virtual machines.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                XDocument document = XDocument.Parse(inactive.Xml, LoadOptions.None);
                XElement root = document.Root ?? throw new InvalidOperationException("The domain XML is invalid.");
                XElement? nic = root.Element("devices")?.Elements("interface").FirstOrDefault();
                string mac = nic?.Element("mac")?.Attribute("address")?.Value
                    ?? throw new InvalidOperationException("The virtual machine NIC MAC address could not be determined.");
                string bridge = nic?.Element("source")?.Attribute("bridge")?.Value
                    ?? throw new InvalidOperationException("The virtual machine bridge could not be determined.");

                XElement? creationElement = root.Element("metadata")?.Elements(XName.Get("creation", "urn:kvmcontrol:creation")).SingleOrDefault();
                CloudInitConfiguration effective = string.IsNullOrWhiteSpace(cloudInit.Ipv4Address)
                    ? cloudInit with { Ipv4Address = creationElement?.Attribute("ipv4")?.Value ?? "dhcp" }
                    : cloudInit;

                VirtualMachineProvisionRequest synthRequest = new(
                    vm.Name,
                    Math.Max(vm.MemoryMiB, 512),
                    Math.Max(vm.VirtualCpuCount, 1),
                    "placeholder.qcow2",
                    bridge,
                    mac,
                    effective,
                    false);
                VirtualMachineProvisioner.ValidateRequest(synthRequest);

                string vmDir = GetManagedVmDirectory(vm.Name);
                EnsureOrdinaryDirectory(vmDir);
                VerifyManagedMarker(vmDir, canonicalUuid);

                string seedPath = Path.Combine(vmDir, "cloud-init.iso");
                string tempSeedPath = Path.Combine(vmDir, $"cloud-init.iso.tmp-{Guid.NewGuid():N}");
                string networkSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(VirtualMachineProvisioner.CreateNetworkConfig(synthRequest))));
                try
                {
                    VirtualMachineProvisioner.CreateCloudInitImage(tempSeedPath, synthRequest);
                    VirtualMachineProvisioner.SetFilePermissions(tempSeedPath);
                    File.Move(tempSeedPath, seedPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempSeedPath))
                    {
                        File.Delete(tempSeedPath);
                    }
                }

                if (creationElement is not null)
                {
                    creationElement.SetAttributeValue("ipv4", effective.Ipv4Address);
                    creationElement.SetAttributeValue("networkSha256", networkSha);
                    await DefineXmlAsync(document.ToString(SaveOptions.DisableFormatting), token);
                }

                return new VmCloudInitUpdateResult(vm.Name, vm.Uuid, effective.UserName, effective.Ipv4Address, networkSha);
            },
            cancellationToken);
    }

    private async Task<VirshVirtualMachine> CloneLockedAsync(CloneVmCommand command, string sourceUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine source = await virshClient.GetVirtualMachineAsync(command.SourceName, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(command.SourceName);
        if (!string.Equals(source.Uuid, sourceUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The source virtual machine UUID does not match.");
        }

        if (await virshClient.GetOwnershipAsync(sourceUuid, cancellationToken) != VirtualMachineOwnership.Full)
        {
            throw new InvalidOperationException("Only natively managed virtual machines can be cloned.");
        }

        if (source.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("Source virtual machine must be shut off before cloning.");
        }

        VirshDomainXml sourceDefinition = await virshClient.DumpXmlAsync(sourceUuid, inactive: true, cancellationToken);
        bool isTemplate = VmTemplateMetadata.Read(sourceDefinition.Xml, sourceUuid).IsTemplate;
        if (command.Linked && !isTemplate)
        {
            throw new InvalidOperationException("Linked clones require the source virtual machine to be marked as a template.");
        }

        if (await virshClient.HasDomainSnapshotsAsync(sourceUuid, cancellationToken))
        {
            throw new InvalidOperationException("Source virtual machine snapshots prevent cloning.");
        }

        if (await virshClient.DomainExistsAsync(command.TargetName, cancellationToken))
        {
            throw new InvalidOperationException($"Target virtual machine '{command.TargetName}' already exists.");
        }

        string sourceDir = GetManagedVmDirectory(command.SourceName);
        string targetDir = GetManagedVmDirectory(command.TargetName);
        if (Directory.Exists(targetDir))
        {
            throw new InvalidOperationException($"Target storage directory '{command.TargetName}' already exists.");
        }

        EnsureOrdinaryDirectory(sourceDir);
        VerifyManagedMarker(sourceDir, sourceUuid);
        string sourceDisk = Path.Combine(sourceDir, "disk.qcow2");
        if (!File.Exists(sourceDisk))
        {
            throw new InvalidOperationException("Source system disk disk.qcow2 was not found.");
        }

        Models.Options.ProvisioningOptions cfg = options.Value;
        XDocument targetDocument = XDocument.Parse(sourceDefinition.Xml, LoadOptions.None);
        XElement root = targetDocument.Root ?? throw new InvalidOperationException("Source domain XML is invalid.");

        ulong targetMemoryMiB = command.MemoryMiB > 0 ? command.MemoryMiB : Math.Max(source.MemoryMiB, 512);
        uint targetCpu = command.VirtualCpuCount > 0 ? command.VirtualCpuCount : Math.Max(source.VirtualCpuCount, 1);
        string bridge = string.IsNullOrWhiteSpace(command.BridgeName)
            ? root.Element("devices")?.Elements("interface").FirstOrDefault()?.Element("source")?.Attribute("bridge")?.Value ?? string.Empty
            : command.BridgeName;
        string mac = string.IsNullOrWhiteSpace(command.MacAddress) ? GenerateLocalUnicastMac() : command.MacAddress;

        VirtualMachineProvisionRequest synthRequest = new(
            command.TargetName,
            targetMemoryMiB,
            targetCpu,
            "placeholder.qcow2",
            bridge,
            mac,
            command.CloudInit,
            command.Start);
        VirtualMachineProvisioner.ValidateRequest(synthRequest);
        if (cfg.AllowedBridges.Length == 0 || !cfg.AllowedBridges.Contains(bridge, StringComparer.Ordinal))
        {
            throw new ArgumentException("The requested bridge is not approved for virtual machines.", nameof(command));
        }

        string newUuid = Guid.NewGuid().ToString("D");
        string targetDisk = Path.Combine(targetDir, "disk.qcow2");
        string targetSeed = Path.Combine(targetDir, "cloud-init.iso");
        string targetVars = Path.Combine(targetDir, "OVMF_VARS.fd");
        string targetXmlPath = Path.Combine(targetDir, "domain.xml");
        string markerPath = Path.Combine(targetDir, VirtualMachineProvisioner.ManagedMarkerFileName);

        Directory.CreateDirectory(targetDir);
        bool defined = false;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(targetDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute);
            }

            await File.WriteAllTextAsync(markerPath, newUuid, new UTF8Encoding(false), cancellationToken);
            VirtualMachineProvisioner.SetFilePermissions(markerPath);

            if (command.Linked)
            {
                await VirtualMachineProvisioner.RunAsync("qemu-img", ["create", "-f", "qcow2", "-b", sourceDisk, "-F", "qcow2", targetDisk], cancellationToken);
            }
            else
            {
                await VirtualMachineProvisioner.RunAsync("qemu-img", ["convert", "-O", "qcow2", sourceDisk, targetDisk], cancellationToken);
            }

            VirtualMachineProvisioner.SetFilePermissions(targetDisk);
            VirtualMachineProvisioner.CreateCloudInitImage(targetSeed, synthRequest);
            VirtualMachineProvisioner.SetFilePermissions(targetSeed);

            string sourceVars = Path.Combine(sourceDir, "OVMF_VARS.fd");
            if (File.Exists(sourceVars))
            {
                File.Copy(sourceVars, targetVars);
                VirtualMachineProvisioner.SetFilePermissions(targetVars);
            }
            else if (File.Exists(cfg.OvmfVarsTemplatePath))
            {
                File.Copy(cfg.OvmfVarsTemplatePath, targetVars);
                VirtualMachineProvisioner.SetFilePermissions(targetVars);
            }

            RewriteCloneDomainXml(root, command.TargetName, newUuid, targetMemoryMiB, targetCpu, targetDisk, targetSeed, targetVars, bridge, mac);
            await File.WriteAllTextAsync(targetXmlPath, targetDocument.ToString(SaveOptions.DisableFormatting), new UTF8Encoding(false), cancellationToken);
            VirtualMachineProvisioner.SetFilePermissions(targetXmlPath);
            defined = true;
            await virshClient.DefineAsync(targetXmlPath, cancellationToken);

            if (command.Start)
            {
                await virshClient.ChangePowerStateAsync(newUuid, VirshPowerAction.Start, cancellationToken);
            }

            return await virshClient.GetVirtualMachineAsync(newUuid, cancellationToken)
                ?? throw new InvalidOperationException("Cloned virtual machine could not be verified after definition.");
        }
        catch
        {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(60));
            try
            {
                if (defined)
                {
                    await virshClient.UndefineIfUuidMatchesAsync(command.TargetName, newUuid, cleanup.Token);
                }

                if (Directory.Exists(targetDir))
                {
                    Directory.Delete(targetDir, recursive: true);
                }
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    private static void RewriteCloneDomainXml(
        XElement root,
        string targetName,
        string newUuid,
        ulong memoryMiB,
        uint cpuCount,
        string targetDisk,
        string targetSeed,
        string targetVars,
        string bridge,
        string mac)
    {
        root.Element("name")!.Value = targetName;
        root.Element("uuid")!.Value = newUuid;
        ulong memoryKiB = memoryMiB * 1024;
        XElement? memory = root.Element("memory");
        if (memory is not null)
        {
            memory.SetAttributeValue("unit", "KiB");
            memory.Value = memoryKiB.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        XElement? currentMemory = root.Element("currentMemory");
        if (currentMemory is not null)
        {
            currentMemory.SetAttributeValue("unit", "KiB");
            currentMemory.Value = memoryKiB.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        XElement? vcpu = root.Element("vcpu");
        if (vcpu is not null)
        {
            vcpu.Attribute("current")?.Remove();
            vcpu.Value = cpuCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        XElement metadata = root.Element("metadata") ?? new XElement("metadata");
        metadata.Elements().Remove();
        metadata.Add(new XElement(
            XName.Get("managed", VirtualMachineOwnershipPolicy.Namespace),
            new XAttribute("version", "1"),
            newUuid));
        if (metadata.Parent is null)
        {
            root.Add(metadata);
        }

        XElement? nvram = root.Element("os")?.Element("nvram");
        if (nvram is not null && File.Exists(targetVars))
        {
            nvram.Value = targetVars;
        }

        XElement? devices = root.Element("devices");
        if (devices is not null)
        {
            XElement? sysDisk = devices.Elements("disk").FirstOrDefault(d => d.Attribute("device")?.Value == "disk");
            sysDisk?.Element("source")?.SetAttributeValue("file", targetDisk);
            XElement? cdrom = devices.Elements("disk").FirstOrDefault(d => d.Attribute("device")?.Value == "cdrom" && d.Element("target")?.Attribute("dev")?.Value == "sda");
            cdrom?.Element("source")?.SetAttributeValue("file", targetSeed);
            XElement? nic = devices.Elements("interface").FirstOrDefault();
            nic?.Element("mac")?.SetAttributeValue("address", mac);
            nic?.Element("source")?.SetAttributeValue("bridge", bridge);
        }
    }

    private async Task<VirshVirtualMachine> RequireManagedDomainAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(uuid, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (vm.Name != name || !string.Equals(vm.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The managed virtual machine identity changed.");
        }

        return vm;
    }

    private async Task DefineXmlAsync(string xml, CancellationToken cancellationToken)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"kvmcontrol-hw-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(tempPath, xml, new UTF8Encoding(false), cancellationToken);
            VirtualMachineProvisioner.SetFilePermissions(tempPath);
            await virshClient.DefineAsync(tempPath, cancellationToken);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private string GetManagedVmDirectory(string name)
    {
        string root = Path.GetFullPath(options.Value.VirtualMachineDirectory);
        string dir = Path.GetFullPath(Path.Combine(root, name));
        if (!dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Virtual machine storage is outside the managed directory.");
        }

        return dir;
    }

    private static string GenerateLocalUnicastMac()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(6);
        bytes[0] = (byte)((bytes[0] & 0xFC) | 0x02);
        return string.Join(':', bytes.Select(b => b.ToString("x2")));
    }

    private static void EnsureOrdinaryDirectory(string path)
    {
        DirectoryInfo info = new(path);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Expected an ordinary managed directory without symbolic links.");
        }
    }

    private static void VerifyManagedMarker(string directory, string expectedUuid)
    {
        string markerPath = Path.Combine(directory, VirtualMachineProvisioner.ManagedMarkerFileName);
        FileInfo info = new(markerPath);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Managed ownership marker is missing or invalid.");
        }

        string marker = File.ReadAllText(markerPath).Trim();
        if (!Guid.TryParse(marker, out _) || !string.Equals(marker, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Virtual machine storage ownership marker does not match.");
        }
    }
}

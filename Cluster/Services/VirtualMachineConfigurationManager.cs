using Cluster.Interface;
using Cluster.Persistence;
using System.Text;
using System.Xml.Linq;

namespace Cluster.Services;

// Shares per-VM locks with provisioning; disk operations require the guest's managed vda image.
public sealed class VirtualMachineConfigurationManager(
    IOptions<Models.Options.ProvisioningOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    ILogger<VirtualMachineConfigurationManager> logger,
    IFullAdoptionStore? fullAdoptionStore = null) : IVirtualMachineConfigurationManager
{
    // Persistent values come from inactive XML; running values come from dominfo.
    public async Task<VirshVirtualMachineConfig> GetConfigAsync(string name, CancellationToken cancellationToken)
    {
        ValidateName(name);
        return await lockManager.RunAsync(
            name,
            async _ =>
            {
                Models.Options.ProvisioningOptions configuration = options.Value;
                VirshVirtualMachine virtualMachine = await RequireManagedVirtualMachineAsync(name, cancellationToken);
                VirshDomainXml definition = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
                VirshVirtualMachineSystemDisk? systemDisk = virtualMachine.ConfigOnly
                    ? null
                    : virtualMachine.FullAdopted
                        ? await GetAdoptedSystemDiskAsync(name, virtualMachine, definition, cancellationToken)
                        : await GetSystemDiskAsync(configuration, name, definition.Definition, cancellationToken);

                bool running = virtualMachine.State == VirshVirtualMachineState.Running;
                return new VirshVirtualMachineConfig(
                    virtualMachine.Name,
                    virtualMachine.State,
                    running,
                    definition.Definition.VirtualCpuCount,
                    definition.Definition.MaximumMemoryKiB / 1024,
                    running ? virtualMachine.VirtualCpuCount : definition.Definition.VirtualCpuCount,
                    running ? virtualMachine.UsedMemoryMiB : definition.Definition.CurrentMemoryKiB / 1024,
                    systemDisk,
                    virtualMachine.ConfigOnly,
                    virtualMachine.FullAdopted);
            },
            cancellationToken);
    }

    // Null keeps the persistent value. Live failures do not roll back persistent changes.
    public async Task<VirshVirtualMachineConfigUpdate> UpdateConfigAsync(string name, uint? virtualCpuCount, ulong? memoryMiB, bool applyLive, CancellationToken cancellationToken)
    {
        ValidateName(name);
        Models.Options.ProvisioningOptions configuration = options.Value;
        VirtualMachineConfigurationPolicy.ValidateUpdate(virtualCpuCount, memoryMiB, configuration.MaximumMemoryMiB, configuration.MaximumVirtualCpuCount);

        return await lockManager.RunAsync(
            name,
            async _ =>
            {
                VirshVirtualMachine virtualMachine = await RequireManagedVirtualMachineAsync(name, cancellationToken);
                VirshDomainXml definition = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
                if (virtualMachine.FullAdopted)
                {
                    await VerifyAdoptedAsync(name, virtualMachine, definition, cancellationToken);
                }

                uint newVirtualCpuCount = virtualCpuCount ?? definition.Definition.VirtualCpuCount;
                ulong newMemoryMiB = memoryMiB ?? definition.Definition.MaximumMemoryKiB / 1024;
                ulong newMemoryKiB = checked(newMemoryMiB * 1024);

                // Redefine inactive XML without an undefine gap, preserving NVRAM, UUID and metadata.
                // This also avoids q35/UEFI quirks in setmaxmem/setvcpus --config.
                string updatedXml = VirshDomainXmlMutator.WithCpuAndMemory(definition.Xml, newVirtualCpuCount, newMemoryKiB);
                if (virtualMachine.ConfigOnly || virtualMachine.FullAdopted)
                {
                    await DefineStagedAsync(updatedXml, cancellationToken);
                }
                else
                {
                    string virtualMachineDirectory = VirtualMachineConfigurationPolicy.ResolveVirtualMachineDirectory(configuration.VirtualMachineDirectory, name);
                    string stagingPath = Path.Combine(virtualMachineDirectory, $".config-update-{Guid.NewGuid():N}.xml");
                    await File.WriteAllTextAsync(stagingPath, updatedXml, new UTF8Encoding(false), cancellationToken);
                    try
                    {
                        SetFilePermissions(stagingPath);
                        await virshClient.DefineAsync(stagingPath, cancellationToken);
                    }
                    finally
                    {
                        try
                        {
                            File.Delete(stagingPath);
                        }
                        catch (Exception exception)
                        {
                            logger.LogWarning(exception, "Unable to remove the staging file {StagingPath}.", stagingPath);
                        }
                    }
                }

                VirshDomainXml applied = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
                VirtualMachineOwnership expectedOwnership = virtualMachine.ConfigOnly ? VirtualMachineOwnership.ConfigurationOnly
                    : virtualMachine.FullAdopted ? VirtualMachineOwnership.AdoptedFull : VirtualMachineOwnership.Full;
                if (applied.Definition.VirtualCpuCount != newVirtualCpuCount || applied.Definition.MaximumMemoryKiB != newMemoryKiB
                    || !string.Equals(applied.Definition.Uuid, definition.Definition.Uuid, StringComparison.OrdinalIgnoreCase)
                    || VirtualMachineOwnershipPolicy.GetOwnership(applied.Xml) != expectedOwnership
                    || !string.Equals(VirtualMachineOwnershipPolicy.Fingerprint(updatedXml), VirtualMachineOwnershipPolicy.Fingerprint(applied.Xml), StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The persistent virtual machine configuration could not be verified.");
                }

                (bool liveApplied, string liveMessage) = await ApplyLiveAsync(name, virtualMachine, virtualCpuCount, memoryMiB, applyLive, cancellationToken);
                VirshVirtualMachine refreshed = await virshClient.GetVirtualMachineAsync(name, cancellationToken) ?? virtualMachine;
                bool running = refreshed.State == VirshVirtualMachineState.Running;

                return new VirshVirtualMachineConfigUpdate(
                    PersistentApplied: true,
                    LiveApplied: liveApplied,
                    LiveMessage: liveMessage,
                    PersistentVirtualCpuCount: applied.Definition.VirtualCpuCount,
                    PersistentMemoryMiB: applied.Definition.MaximumMemoryKiB / 1024,
                    LiveVirtualCpuCount: running ? refreshed.VirtualCpuCount : applied.Definition.VirtualCpuCount,
                    LiveMemoryMiB: running ? refreshed.UsedMemoryMiB : applied.Definition.CurrentMemoryKiB / 1024);
            },
            cancellationToken);
    }

    // Growth only, up to 1048576 GiB; verifies capacity after live block or offline image resize.
    // Returned capacity is rounded up to GiB.
    public async Task<VirshVirtualMachineSystemDisk> ResizeSystemDiskAsync(string name, ulong sizeGiB, CancellationToken cancellationToken)
    {
        ValidateName(name);
        return await lockManager.RunAsync(
            name,
            async _ =>
            {
                Models.Options.ProvisioningOptions configuration = options.Value;
                VirshVirtualMachine domain = await RequireManagedVirtualMachineAsync(name, cancellationToken);
                VirtualMachineOwnershipPolicy.RequireFull(domain);
                VirshDomainXml definition = await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken);
                if (domain.FullAdopted)
                {
                    return await ResizeAdoptedSystemDiskAsync(name, domain, definition, sizeGiB, cancellationToken);
                }

                VirshDomainDisk systemDisk = VirtualMachineConfigurationPolicy.FindManagedSystemDisk(
                    definition.Definition.Disks,
                    Path.Combine(Path.GetFullPath(configuration.VirtualMachineDirectory), name));
                string diskPath = systemDisk.SourceFile!;

                ulong currentBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(diskPath, cancellationToken);
                VirtualMachineConfigurationPolicy.ValidateDiskGrowth(currentBytes, sizeGiB);
                ulong requestedBytes = VirtualMachineConfigurationPolicy.GiBToBytes(sizeGiB);

                if (domain.State == VirshVirtualMachineState.Running)
                {
                    await virshClient.ResizeBlockDeviceAsync(name, systemDisk.TargetDevice, requestedBytes, cancellationToken);
                }
                else
                {
                    await virshClient.ResizeDiskImageAsync(diskPath, requestedBytes, cancellationToken);
                }

                ulong actualBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(diskPath, cancellationToken);
                if (actualBytes < requestedBytes)
                {
                    throw new InvalidOperationException("The system disk size could not be verified after the resize.");
                }

                return new VirshVirtualMachineSystemDisk(
                    VirtualMachineConfigurationPolicy.SystemDiskFileName,
                    VirtualMachineConfigurationPolicy.BytesToGiB(actualBytes));
            },
            cancellationToken);
    }

    private async Task<FullAdoptionManifest> VerifyAdoptedAsync(string name, VirshVirtualMachine domain, VirshDomainXml definition, CancellationToken cancellationToken)
    {
        string? liveXml = domain.State == VirshVirtualMachineState.Shutoff
            ? null
            : (await virshClient.DumpXmlAsync(name, inactive: false, cancellationToken)).Xml;
        FullAdoptionManifest manifest = await FullAdoptionSafety.VerifyAsync(name, domain, definition.Xml, liveXml, fullAdoptionStore, virshClient, options.Value, requireActive: true, cancellationToken);
        if (manifest.Status != "active")
        {
            throw new InvalidOperationException("The full adoption lifecycle does not permit configuration or resize changes.");
        }

        return manifest;
    }

    private async Task<VirshVirtualMachineSystemDisk?> GetAdoptedSystemDiskAsync(string name, VirshVirtualMachine domain, VirshDomainXml definition, CancellationToken cancellationToken)
    {
        FullAdoptionManifest manifest = await VerifyAdoptedAsync(name, domain, definition, cancellationToken);
        VirshDomainDisk? disk = SelectAdoptedSystemDisk(definition);
        if (disk is null)
        {
            return null;
        }

        FullAdoptionResource? resource = manifest.Resources.SingleOrDefault(item => item.Target == disk.TargetDevice && item.Kind.StartsWith("disk:", StringComparison.Ordinal));
        bool canResize = resource is { Managed: true, CanResize: true };
        string reason = canResize ? string.Empty : resource?.Reason ?? "This disk is retained and is not owned by KvmControl.";
        ulong sizeBytes = 0;
        if (resource is { Managed: true })
        {
            sizeBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(resource.Path, cancellationToken);
            if (await virshClient.GetDiskImageHasSnapshotsAsync(resource.Path, cancellationToken))
            {
                canResize = false;
                reason = "Disk snapshots prevent resize.";
            }
        }

        return new VirshVirtualMachineSystemDisk(FullAdoptionSafety.GetDisplayFile(disk.SourceFile ?? string.Empty), VirtualMachineConfigurationPolicy.BytesToGiB(sizeBytes), disk.TargetDevice, canResize, reason, Adopted: true);
    }

    private async Task<VirshVirtualMachineSystemDisk> ResizeAdoptedSystemDiskAsync(string name, VirshVirtualMachine domain, VirshDomainXml definition, ulong sizeGiB, CancellationToken cancellationToken)
    {
        FullAdoptionManifest manifest = await VerifyAdoptedAsync(name, domain, definition, cancellationToken);
        VirshDomainDisk disk = SelectAdoptedSystemDisk(definition) ?? throw new InvalidOperationException("There is no adopted system disk.");
        FullAdoptionResource resource = manifest.Resources.SingleOrDefault(item => item.Target == disk.TargetDevice && item.Kind == "disk:file:rw")
            ?? throw new InvalidOperationException("The system disk is not in the adoption manifest.");
        if (!resource.Managed || !resource.CanResize || resource.Format is not ("raw" or "qcow2")
            || await virshClient.GetDiskImageHasSnapshotsAsync(resource.Path, cancellationToken)
            || !string.Equals(await virshClient.GetDiskImageFormatAsync(resource.Path, cancellationToken), resource.Format, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The adopted system disk cannot be safely resized.");
        }

        ulong currentBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(resource.Path, cancellationToken);
        VirtualMachineConfigurationPolicy.ValidateDiskGrowth(currentBytes, sizeGiB);
        ulong requestedBytes = VirtualMachineConfigurationPolicy.GiBToBytes(sizeGiB);
        await VerifyAdoptedAsync(name, domain, await virshClient.DumpXmlAsync(name, inactive: true, cancellationToken), cancellationToken);
        if (domain.State == VirshVirtualMachineState.Running)
        {
            await virshClient.ResizeBlockDeviceAsync(domain.Uuid, disk.TargetDevice, requestedBytes, cancellationToken);
        }
        else if (domain.State == VirshVirtualMachineState.Shutoff)
        {
            await virshClient.ResizeDiskImageAsync(resource.Path, requestedBytes, resource.Format, cancellationToken);
        }
        else
        {
            throw new InvalidOperationException("The virtual machine must be running or shut off before disk resize.");
        }

        if (AdoptionFileIdentity.Read(resource.Path) != resource.Identity)
        {
            throw new InvalidOperationException("The adopted disk identity changed during resize.");
        }

        ulong actualBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(resource.Path, cancellationToken);
        if (actualBytes < requestedBytes)
        {
            throw new InvalidOperationException("The adopted system disk capacity could not be verified after resize.");
        }

        return new VirshVirtualMachineSystemDisk(FullAdoptionSafety.GetDisplayFile(resource.Path), VirtualMachineConfigurationPolicy.BytesToGiB(actualBytes), disk.TargetDevice, true, string.Empty, true);
    }

    private static VirshDomainDisk? SelectAdoptedSystemDisk(VirshDomainXml definition)
    {
        System.Xml.Linq.XElement root = System.Xml.Linq.XElement.Parse(definition.Xml);
        string? bootTarget = root.Elements("devices").Elements("disk")
            .Where(element => element.Attribute("device")?.Value is null or "disk" && element.Element("readonly") is null)
            .Select(element => new { Element = element, Order = uint.TryParse(element.Element("boot")?.Attribute("order")?.Value, out uint order) ? order : uint.MaxValue })
            .Where(item => item.Order != uint.MaxValue)
            .OrderBy(item => item.Order)
            .Select(item => item.Element.Element("target")?.Attribute("dev")?.Value)
            .FirstOrDefault();
        VirshDomainDisk[] disks = definition.Definition.Disks.Where(disk => disk.Device == "disk" && !disk.ReadOnly).ToArray();
        return disks.FirstOrDefault(disk => disk.TargetDevice == bootTarget)
            ?? disks.FirstOrDefault(disk => disk.TargetDevice == "vda")
            ?? disks.FirstOrDefault();
    }

    private async Task<(bool LiveApplied, string LiveMessage)> ApplyLiveAsync(
        string name,
        VirshVirtualMachine virtualMachine,
        uint? virtualCpuCount,
        ulong? memoryMiB,
        bool applyLive,
        CancellationToken cancellationToken)
    {
        if (virtualMachine.State != VirshVirtualMachineState.Running)
        {
            // The next boot uses the persistent values; no live update is needed.
            return (true, string.Empty);
        }

        if (!applyLive)
        {
            return (false, "Live application was not requested; the running virtual machine keeps its previous resources until it is restarted.");
        }

        List<string> failures = new();
        if (virtualCpuCount is { } requestedCpu && requestedCpu != virtualMachine.VirtualCpuCount)
        {
            try
            {
                await virshClient.SetVirtualCpuCountLiveAsync(name, requestedCpu, cancellationToken);
            }
            catch (VirshCommandException exception)
            {
                logger.LogWarning(exception, "Unable to apply the virtual CPU count live to {VirtualMachineName}.", name);
                failures.Add("the virtual CPU count could not be changed while running");
            }
        }

        if (memoryMiB is { } requestedMemory && checked(requestedMemory * 1024) != virtualMachine.UsedMemoryMiB * 1024)
        {
            try
            {
                await virshClient.SetMemoryLiveAsync(name, checked(requestedMemory * 1024), cancellationToken);
            }
            catch (VirshCommandException exception)
            {
                logger.LogWarning(exception, "Unable to apply the memory amount live to {VirtualMachineName}.", name);
                failures.Add("the memory amount could not be changed while running");
            }
        }

        return failures.Count == 0
            ? (true, string.Empty)
            : (false, $"The persistent configuration was updated, but {string.Join(" and ", failures)}. A restart applies the new values.");
    }

    private async Task<VirshVirtualMachineSystemDisk> GetSystemDiskAsync(
        Models.Options.ProvisioningOptions configuration,
        string name,
        VirshDomainDefinition definition,
        CancellationToken cancellationToken)
    {
        VirshDomainDisk systemDisk = VirtualMachineConfigurationPolicy.FindManagedSystemDisk(
            definition.Disks,
            Path.Combine(Path.GetFullPath(configuration.VirtualMachineDirectory), name));
        ulong sizeBytes = await virshClient.GetDiskImageVirtualSizeBytesAsync(systemDisk.SourceFile!, cancellationToken);
        return new VirshVirtualMachineSystemDisk(
            VirtualMachineConfigurationPolicy.SystemDiskFileName,
            VirtualMachineConfigurationPolicy.BytesToGiB(sizeBytes));
    }

    private static void ValidateName(string name)
    {
        if (!VirtualMachineConfigurationPolicy.IsNameValid(name))
        {
            throw new ArgumentException("Virtual machine name is invalid.", nameof(name));
        }
    }

    private async Task<VirshVirtualMachine> RequireManagedVirtualMachineAsync(string name, CancellationToken cancellationToken)
    {
        if (!await virshClient.DomainExistsAsync(name, cancellationToken))
        {
            throw new VirtualMachineNotFoundException(name);
        }

        return await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("Virtual machine is not managed by KvmControl.");
    }

    private async Task DefineStagedAsync(string updatedXml, CancellationToken cancellationToken)
    {
        DirectoryInfo staging = Directory.CreateTempSubdirectory("kvmcontrol-config-");
        string stagingDirectory = staging.FullName;
        string stagingPath = Path.Combine(stagingDirectory, "config.xml");
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(stagingDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            await using (FileStream stream = new(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stagingPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                await using StreamWriter writer = new(stream, new UTF8Encoding(false));
                await writer.WriteAsync(updatedXml.AsMemory(), cancellationToken);
            }

            await virshClient.DefineAsync(stagingPath, cancellationToken);
        }
        finally
        {
            try
            {
                Directory.Delete(stagingDirectory, true);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Unable to remove the private configuration staging directory.");
            }
        }
    }

    private static void SetDirectoryPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void SetFilePermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}

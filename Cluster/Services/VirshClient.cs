using Cluster.Interface;
using Cluster.Persistence;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed partial class VirshClient(
    IOptions<Models.Options.LibvirtOptions> options,
    Func<string, IReadOnlyList<string>, CancellationToken, Task<string>>? commandRunner = null,
    IFullAdoptionStore? fullAdoptionStore = null,
    IOptions<Models.Options.ProvisioningOptions>? provisioningOptions = null) : IVirshClient, INodeMetricsInventory
{
    private const int _commandTimeoutSeconds = 30;
    private readonly string _uri = options.Value.Uri;

    public async Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken)
    {
        string uri = await RunAsync(["uri"], cancellationToken);
        string hostName = await RunAsync(["hostname"], cancellationToken);
        string version = await RunAsync(["version", "--daemon"], cancellationToken);

        return new VirshHostStatus(hostName, uri, "QEMU", version);
    }

    public async Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> names = await ListDomainNamesAsync(cancellationToken);
        List<VirshVirtualMachine> virtualMachines = new(names.Count);

        foreach (string name in names)
        {
            VirshVirtualMachine? virtualMachine = await GetVirtualMachineAsync(name, cancellationToken);
            if (virtualMachine is not null)
            {
                virtualMachines.Add(virtualMachine);
            }
        }

        return virtualMachines;
    }

    public async Task<string> GetDomainStatsAsync(CancellationToken cancellationToken)
    {
        // Sample all active domains in one call rather than querying each guest separately.
        return await RunAsync(["domstats", "--list-active", "--cpu-total", "--vcpu", "--balloon", "--interface", "--block", "--raw"], cancellationToken);
    }

    async Task<IReadOnlyList<NodeMetricsIdentity>> INodeMetricsInventory.ListAsync(CancellationToken cancellationToken)
    {
        string output = await RunAsync(["list", "--all", "--uuid", "--id", "--name"], cancellationToken);
        return NodeMetricsParser.ParseInventory(output);
    }

    public async Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            VirshVirtualMachine virtualMachine = await GetVirtualMachineRequiredAsync(name, cancellationToken);
            VirtualMachineOwnership ownership = await GetOwnershipAsync(name, cancellationToken);
            return ownership == VirtualMachineOwnership.None ? null : virtualMachine with
            {
                ConfigOnly = ownership == VirtualMachineOwnership.ConfigurationOnly,
                FullAdopted = ownership == VirtualMachineOwnership.AdoptedFull,
            };
        }
        catch (VirshCommandException exception) when (IsDomainNotFound(exception))
        {
            return null;
        }
    }

    public async Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await GetVirtualMachineRequiredAsync(name, cancellationToken);
            return true;
        }
        catch (VirshCommandException exception) when (IsDomainNotFound(exception))
        {
            return false;
        }
    }

    public async Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken)
    {
        VirshVirtualMachine domain = await GetVirtualMachineRequiredAsync(name, cancellationToken);
        string reference = domain.Uuid;
        VirtualMachineOwnership ownership = await GetOwnershipAsync(reference, cancellationToken);
        if (ownership == VirtualMachineOwnership.None)
        {
            throw new InvalidOperationException("Virtual machine is not managed by KvmControl.");
        }

        if (ownership == VirtualMachineOwnership.AdoptedFull)
        {
            VirshDomainXml definition = await DumpXmlAsync(reference, inactive: true, cancellationToken);
            string? liveXml = domain.State == VirshVirtualMachineState.Shutoff ? null : (await DumpXmlAsync(reference, inactive: false, cancellationToken)).Xml;
            FullAdoptionManifest manifest = await FullAdoptionSafety.VerifyAsync(
                domain.Name,
                domain,
                definition.Xml,
                liveXml,
                fullAdoptionStore,
                this,
                provisioningOptions?.Value ?? new Models.Options.ProvisioningOptions(),
                requireActive: true,
                cancellationToken);
            if (manifest.Status != "active" && !(manifest.Status == "deleting" && action == VirshPowerAction.ForceOff))
            {
                throw new InvalidOperationException("The full adoption lifecycle does not permit this power operation.");
            }
        }

        if (action is VirshPowerAction.Start or VirshPowerAction.Reboot or VirshPowerAction.Reset or VirshPowerAction.Resume)
        {
            VirshDomainXml inactiveDefinition = await DumpXmlAsync(reference, inactive: true, cancellationToken);
            if (VmTemplateMetadata.Read(inactiveDefinition.Xml, domain.Uuid).IsTemplate)
            {
                throw new InvalidOperationException("Template virtual machines cannot be started. Clone the template instead.");
            }
        }

        string command = action switch
        {
            VirshPowerAction.Start => "start",
            VirshPowerAction.Shutdown => "shutdown",
            VirshPowerAction.Reboot => "reboot",
            VirshPowerAction.ForceOff => "destroy",
            VirshPowerAction.Reset => "reset",
            VirshPowerAction.Pause => "suspend",
            VirshPowerAction.Resume => "resume",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

        await RunAsync([command, reference], cancellationToken);
        return await GetVirtualMachineAsync(reference, cancellationToken)
            ?? throw new InvalidOperationException("Virtual machine ownership could not be verified after the power change.");
    }

    public async Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken)
    {
        await RunAsync(["define", domainXmlPath], cancellationToken);
    }

    // Remove NVRAM too; absent domains are ignored so cleanup can be retried.
    public async Task UndefineAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(["undefine", name, "--nvram"], cancellationToken);
        }
        catch (VirshCommandException exception) when (IsDomainNotFound(exception))
        {
        }
    }

    public async Task<bool> UndefinePreservingNvramIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine? domain = await GetVirtualMachineByNameAsync(name, cancellationToken);
        if (domain is null)
        {
            return true;
        }

        if (!string.Equals(domain.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (domain.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("The virtual machine must be shut off before it can be undefined safely.");
        }

        if (await HasDomainSnapshotsAsync(uuid, cancellationToken))
        {
            throw new InvalidOperationException("Libvirt domain snapshots prevent safe undefine.");
        }

        await RunAsync(["undefine", uuid, "--keep-nvram"], cancellationToken);
        return await GetVirtualMachineByNameAsync(name, cancellationToken) is null;
    }

    // Only remove the expected UUID; a replacement with the same name must survive rollback.
    public async Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine? virtualMachine = await GetVirtualMachineByNameAsync(name, cancellationToken);
        if (virtualMachine is null)
        {
            return true;
        }

        if (!string.Equals(virtualMachine.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (virtualMachine.State != VirshVirtualMachineState.Shutoff)
        {
            await ChangePowerStateAsync(name, VirshPowerAction.ForceOff, cancellationToken);
        }

        await UndefineAsync(name, cancellationToken);
        VirshVirtualMachine? remaining = await GetVirtualMachineByNameAsync(name, cancellationToken);
        return remaining is null;
    }

    public async Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken)
    {
        string output = await RunAsync(["vncdisplay", name], cancellationToken);
        int separator = output.LastIndexOf(':');
        if (separator < 0 || (separator != 0 && output[..separator] != "127.0.0.1")
            || !int.TryParse(output.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int display)
            || display is < 0 or > 59635)
        {
            throw new InvalidOperationException("The virtual machine does not have a supported loopback TCP VNC display.");
        }

        return 5900 + display;
    }

    public async Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken)
    {
        return await GetOwnershipAsync(name, cancellationToken) != VirtualMachineOwnership.None;
    }

    public async Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            VirshVirtualMachine domain = await GetVirtualMachineRequiredAsync(name, cancellationToken);
            string xml = await RunAsync(domain.Persistent ? ["dumpxml", "--inactive", name] : ["dumpxml", name], cancellationToken);
            string? liveXml = domain.Persistent && domain.State != VirshVirtualMachineState.Shutoff
                ? await RunAsync(["dumpxml", name], cancellationToken)
                : null;
            VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.Resolve(xml, liveXml);
            if (ownership == VirtualMachineOwnership.AdoptedFull)
            {
                if (!domain.Persistent || fullAdoptionStore is null)
                {
                    return VirtualMachineOwnership.None;
                }

                XElementMarker marker = VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(xml);
                FullAdoptionManifest? manifest = await fullAdoptionStore.GetAsync(domain.Uuid, cancellationToken);
                if (manifest is null || manifest.Name != domain.Name || manifest.AdoptionId != marker.AdoptionId
                    || manifest.StorageFingerprint != marker.StorageFingerprint
                    || manifest.Status is not ("prepared" or "active" or "deleting")
                    || FullAdoptionSafety.Fingerprint(manifest.Resources) != manifest.StorageFingerprint)
                {
                    return VirtualMachineOwnership.None;
                }
            }

            return !domain.Persistent && ownership == VirtualMachineOwnership.ConfigurationOnly ? VirtualMachineOwnership.None : ownership;
        }
        catch (VirshCommandException exception) when (IsDomainNotFound(exception))
        {
            return VirtualMachineOwnership.None;
        }
    }

    public async Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken)
    {
        string output = await RunAsync(["list", "--all", "--name"], cancellationToken);
        return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    public Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken)
    {
        return GetVirtualMachineByNameAsync(name, cancellationToken);
    }

    public async Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        await RunAsync(["metadata", uuid, "--uri", VirtualMachineOwnershipPolicy.Namespace, "--key", "kvmcontrol", "--set", VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(uuid), "--config"], cancellationToken);
    }

    public async Task SetFullAdoptionMetadataAsync(string name, string uuid, string adoptionId, string storageFingerprint, CancellationToken cancellationToken)
    {
        string marker = VirtualMachineOwnershipPolicy.CreateFullAdoptionMarker(uuid, adoptionId, storageFingerprint);
        await RunAsync(["metadata", uuid, "--uri", VirtualMachineOwnershipPolicy.Namespace, "--key", "kvmcontrol", "--set", marker, "--config"], cancellationToken);
    }

    public async Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken)
    {
        string output = inactive
            ? await RunAsync(["dumpxml", "--inactive", name], cancellationToken)
            : await RunAsync(["dumpxml", name], cancellationToken);
        return new VirshDomainXml(output, VirshDomainXmlParser.Parse(output));
    }

    public async Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken)
    {
        await RunAsync(["setvcpus", name, virtualCpuCount.ToString(CultureInfo.InvariantCulture), "--live"], cancellationToken);
    }

    public async Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken)
    {
        await RunAsync(["setmem", name, memoryKiB.ToString(CultureInfo.InvariantCulture), "--live"], cancellationToken);
    }

    public async Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken)
    {
        string size = sizeBytes.ToString(CultureInfo.InvariantCulture) + "B";
        await RunAsync(["blockresize", name, targetDevice, size], cancellationToken);
    }

    public async Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken)
    {
        await RunQemuImgAsync(["resize", diskPath, sizeBytes.ToString(CultureInfo.InvariantCulture)], cancellationToken);
    }

    public async Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, string format, CancellationToken cancellationToken)
    {
        if (format is not ("raw" or "qcow2"))
        {
            throw new InvalidOperationException("Only verified raw and qcow2 images can be resized.");
        }

        await RunQemuImgAsync(["resize", "-f", format, diskPath, sizeBytes.ToString(CultureInfo.InvariantCulture)], cancellationToken);
    }

    public async Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken)
    {
        string output = await RunQemuImgAsync(["info", "--force-share", "--output=json", diskPath], cancellationToken);
        using JsonDocument document = JsonDocument.Parse(output);
        if (!document.RootElement.TryGetProperty("virtual-size", out JsonElement size) || size.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException("The disk image information does not contain a virtual size.");
        }

        return size.GetUInt64();
    }

    public async Task<IReadOnlyList<string>> GetDiskBackingChainAsync(string diskPath, CancellationToken cancellationToken)
    {
        string output = await RunQemuImgAsync(["info", "--force-share", "--output=json", "--backing-chain", diskPath], cancellationToken);
        using JsonDocument document = JsonDocument.Parse(output);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("The disk backing-chain information is invalid.");
        }

        List<string> paths = new();
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("filename", out JsonElement fileName) || fileName.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("The disk backing chain contains an unknown source.");
            }

            paths.Add(Path.GetFullPath(fileName.GetString()!));
        }

        return paths;
    }

    public async Task<bool> GetDiskImageHasSnapshotsAsync(string diskPath, CancellationToken cancellationToken)
    {
        string output = await RunQemuImgAsync(["info", "--force-share", "--output=json", diskPath], cancellationToken);
        using JsonDocument document = JsonDocument.Parse(output);
        return document.RootElement.TryGetProperty("snapshots", out JsonElement snapshots)
            && snapshots.ValueKind == JsonValueKind.Array
            && snapshots.GetArrayLength() > 0;
    }

    public async Task<string> GetDiskImageFormatAsync(string diskPath, CancellationToken cancellationToken)
    {
        string output = await RunQemuImgAsync(["info", "--force-share", "--output=json", diskPath], cancellationToken);
        using JsonDocument document = JsonDocument.Parse(output);
        return document.RootElement.TryGetProperty("format", out JsonElement format) && format.ValueKind == JsonValueKind.String
            ? format.GetString() ?? string.Empty
            : throw new InvalidOperationException("The disk image format could not be verified.");
    }

    public async Task<bool> HasDomainSnapshotsAsync(string uuid, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(uuid, out Guid expectedUuid) || expectedUuid == Guid.Empty)
        {
            throw new InvalidOperationException("The domain snapshot inventory requires a verified UUID.");
        }

        VirshVirtualMachine domain = await GetDomainAsync(uuid, cancellationToken)
            ?? throw new InvalidOperationException("The domain disappeared during snapshot inspection.");
        if (!Guid.TryParse(domain.Uuid, out Guid actualUuid) || actualUuid != expectedUuid)
        {
            throw new InvalidOperationException("The domain identity changed during snapshot inspection.");
        }

        return (await ListSnapshotNamesAsync(expectedUuid.ToString(), cancellationToken)).Count > 0;
    }

    public async Task<bool> HasExternalDomainReferenceAsync(string diskPath, string excludingUuid, CancellationToken cancellationToken)
    {
        string expected = Path.GetFullPath(diskPath);
        string expectedIdentity = AdoptionFileIdentity.Read(expected);
        if (!Guid.TryParse(excludingUuid, out Guid excludedUuid) || excludedUuid == Guid.Empty)
        {
            throw new InvalidOperationException("Storage inspection requires a verified domain UUID.");
        }

        foreach (string name in await ListDomainNamesAsync(cancellationToken))
        {
            VirshVirtualMachine domain = await GetDomainAsync(name, cancellationToken)
                ?? throw new InvalidOperationException("The domain inventory changed during storage inspection.");
            if (!Guid.TryParse(domain.Uuid, out Guid domainUuid) || domainUuid == Guid.Empty)
            {
                throw new InvalidOperationException("A domain UUID could not be verified during storage inspection.");
            }

            bool ownDomain = domainUuid == excludedUuid;
            string reference = domainUuid.ToString();
            List<VirshDomainXml> definitions = [await DumpXmlAsync(reference, domain.Persistent, cancellationToken)];
            if (domain.Persistent && domain.State != VirshVirtualMachineState.Shutoff)
            {
                definitions.Add(await DumpXmlAsync(reference, inactive: false, cancellationToken));
            }

            foreach (VirshDomainXml definition in definitions)
            {
                if (!Guid.TryParse(definition.Definition.Uuid, out Guid definitionUuid) || definitionUuid != domainUuid)
                {
                    throw new InvalidOperationException("The domain identity changed during storage inspection.");
                }

                if (await XmlReferencesFileAsync(XElement.Parse(definition.Xml), ownDomain, expected, expectedIdentity, cancellationToken))
                {
                    return true;
                }
            }

            // Snapshot XML retains historical domains and external overlays even for the excluded guest.
            foreach (string snapshotName in await ListSnapshotNamesAsync(reference, cancellationToken))
            {
                string snapshotXml = await RunAsync(["snapshot-dumpxml", reference, snapshotName], cancellationToken);
                XElement snapshot;
                try
                {
                    snapshot = XElement.Parse(snapshotXml);
                }
                catch (System.Xml.XmlException exception)
                {
                    throw new InvalidOperationException("A domain snapshot could not be safely inspected.", exception);
                }

                XElement[] historicalDomains = snapshot.Elements("domain").Concat(snapshot.Elements("inactiveDomain")).ToArray();
                if (snapshot.Name != "domainsnapshot" || snapshot.Element("name")?.Value != snapshotName || historicalDomains.Length == 0
                    || historicalDomains.Any(element => !Guid.TryParse(element.Element("uuid")?.Value, out Guid historicalUuid) || historicalUuid != domainUuid))
                {
                    throw new InvalidOperationException("A domain snapshot identity or historical configuration could not be verified.");
                }

                if (await XmlReferencesFileAsync(snapshot, ownDomain: false, expected, expectedIdentity, cancellationToken))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private async Task<IReadOnlyList<string>> ListSnapshotNamesAsync(string uuid, CancellationToken cancellationToken)
    {
        string output = await RunAsync(["snapshot-list", uuid, "--name"], cancellationToken);
        string[] names = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.TrimEnd('\r')).ToArray();
        if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
        {
            throw new InvalidOperationException("The domain snapshot inventory could not be verified.");
        }

        return names;
    }

    private async Task<bool> XmlReferencesFileAsync(
        XElement root,
        bool ownDomain,
        string expected,
        string expectedIdentity,
        CancellationToken cancellationToken)
    {
        List<string> directPaths = root.Descendants().Attributes()
            .Where(attribute => attribute.Name.LocalName is "file" or "dev" or "template")
            .Select(attribute => attribute.Value)
            .Where(Path.IsPathFullyQualified)
            .Concat(root.Descendants("os").Elements("loader").Select(element => element.Value.Trim()).Where(Path.IsPathFullyQualified))
            .Concat(root.Descendants("os").Elements("nvram").Where(element => !element.HasElements).Select(element => element.Value.Trim()).Where(Path.IsPathFullyQualified))
            .ToList();
        Dictionary<XElement, string> volumePaths = new();
        foreach (XElement source in root.Descendants("source").Where(element => element.Attribute("pool") is not null
            || element.Attribute("volume") is not null || element.Parent?.Attribute("type")?.Value == "volume"))
        {
            string? pool = source.Attribute("pool")?.Value;
            string? volume = source.Attribute("volume")?.Value;
            if (string.IsNullOrWhiteSpace(pool) || string.IsNullOrWhiteSpace(volume))
            {
                throw new InvalidOperationException("A storage-pool volume reference is incomplete.");
            }

            string path = (await RunAsync(["vol-path", "--pool", pool, "--vol", volume], cancellationToken)).Trim();
            if (path.IndexOfAny(['\r', '\n', '\0']) >= 0 || !Path.IsPathFullyQualified(path))
            {
                throw new InvalidOperationException("A storage-pool volume could not be resolved to an absolute host path.");
            }

            // Only local, regular volume paths can be resolved without guessing storage backend semantics.
            string volumeIdentity = AdoptionFileIdentity.Read(path);
            if (ownDomain && (PathsEqual(path, expected) || string.Equals(volumeIdentity, expectedIdentity, StringComparison.Ordinal)))
            {
                return true;
            }

            volumePaths.Add(source, path);
            directPaths.Add(path);
        }

        if (!ownDomain && directPaths.Any(path => ReferencesFile(path, expected, expectedIdentity)))
        {
            return true;
        }

        foreach (XElement disk in root.Descendants("disk"))
        {
            XElement? source = disk.Element("source");
            if ((disk.Attribute("type")?.Value == "volume" || disk.Attribute("snapshot")?.Value == "external") && source is null)
            {
                throw new InvalidOperationException("A domain disk storage source is missing.");
            }

            if (source is null)
            {
                continue;
            }

            string sourceType = disk.Attribute("type")?.Value ?? "file";
            if (sourceType is not ("file" or "volume"))
            {
                // Remote and block sources cannot be safely equated to local regular files.
                throw new InvalidOperationException("A domain contains an unresolved storage source.");
            }

            string? path = sourceType == "volume" ? volumePaths.GetValueOrDefault(source) : source.Attribute("file")?.Value;
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            {
                throw new InvalidOperationException("A domain references an unresolved storage path.");
            }

            string? format = disk.Element("driver")?.Attribute("type")?.Value;
            if (string.Equals(format, "raw", StringComparison.OrdinalIgnoreCase))
            {
                // Raw attachments have no image backing metadata. Never probe arbitrary raw content here.
                continue;
            }

            if (!string.Equals(format, "qcow2", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("A domain disk has an unknown image format; backing references cannot be excluded.");
            }

            IReadOnlyList<string> chain = await GetDiskBackingChainAsync(Path.GetFullPath(path), cancellationToken);
            if (chain.Count == 0 || !PathsEqual(chain[0], path))
            {
                throw new InvalidOperationException("A domain disk backing chain could not be verified.");
            }

            for (int index = 0; index < chain.Count; index++)
            {
                if ((!ownDomain || index > 0) && ReferencesFile(chain[index], expected, expectedIdentity))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public async Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(password, "^[A-Za-z0-9+/]{8}$", RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("VNC password format is invalid.", nameof(password));
        }

        await RunAsync(["qemu-monitor-command", name, "--hmp", $"set_password vnc {password}"], cancellationToken);
        await RunAsync(["qemu-monitor-command", name, "--hmp", $"expire_password vnc +{Math.Clamp((int)lifetime.TotalSeconds, 1, 1800)}"], cancellationToken);
    }

    public async Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken)
    {
        await RunAsync(["qemu-monitor-command", name, "--hmp", "expire_password vnc now"], cancellationToken);
    }

    private async Task<VirshVirtualMachine?> GetVirtualMachineByNameAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return await GetVirtualMachineRequiredAsync(name, cancellationToken);
        }
        catch (VirshCommandException exception) when (IsDomainNotFound(exception))
        {
            return null;
        }
    }

    private async Task<VirshVirtualMachine> GetVirtualMachineRequiredAsync(string name, CancellationToken cancellationToken)
    {
        string output = await RunAsync(["dominfo", name], cancellationToken);
        Dictionary<string, string> values = ParseDomInfo(output);

        return new VirshVirtualMachine(
            values["Name"],
            values["UUID"],
            int.TryParse(values.GetValueOrDefault("Id"), out int id) ? id : -1,
            ParseState(values["State"]),
            ulong.TryParse(values.GetValueOrDefault("Max memory")?.Split(' ', 2)[0], out ulong memoryKiB) ? memoryKiB / 1024 : 0,
            uint.TryParse(values.GetValueOrDefault("CPU(s)"), out uint virtualCpuCount) ? virtualCpuCount : 0,
            string.Equals(values.GetValueOrDefault("Persistent"), "yes", StringComparison.OrdinalIgnoreCase),
            ulong.TryParse(values.GetValueOrDefault("Used memory")?.Split(' ', 2)[0], out ulong usedMemoryKiB) ? usedMemoryKiB / 1024 : 0);
    }

    private async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        List<string> fullArguments = ["--connect", _uri, .. arguments];
        return await (commandRunner ?? RunProcessAsync)("virsh", fullArguments, cancellationToken);
    }

    private async Task<string> RunQemuImgAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        return await (commandRunner ?? RunProcessAsync)("qemu-img", arguments, cancellationToken);
    }

    private static async Task<string> RunProcessAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new(fileName)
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

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Unable to start {fileName}.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
        using CancellationTokenSource linkedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(linkedTokenSource.Token);
        Task<string> standardError = process.StandardError.ReadToEndAsync(linkedTokenSource.Token);
        try
        {
            await process.WaitForExitAsync(linkedTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            KillProcess(process);
            throw;
        }

        string output = await standardOutput;
        string error = await standardError;

        if (process.ExitCode != 0)
        {
            throw new VirshCommandException(process.ExitCode, error.Trim());
        }

        return output.Trim();
    }

    private static void KillProcess(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(true);
            process.WaitForExit();
        }
    }

    private static bool ReferencesFile(string path, string expected, string expectedIdentity)
    {
        if (PathsEqual(path, expected))
        {
            return true;
        }

        if (!File.Exists(path))
        {
            throw new InvalidOperationException("A domain storage reference could not be inspected safely.");
        }

        return string.Equals(AdoptionFileIdentity.Read(path), expectedIdentity, StringComparison.Ordinal);
    }

    private static bool PathsEqual(string first, string second)
    {
        return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool IsDomainNotFound(VirshCommandException exception)
    {
        return exception.StandardError.Contains("failed to get domain", StringComparison.OrdinalIgnoreCase)
            || exception.StandardError.Contains("domain not found", StringComparison.OrdinalIgnoreCase);
    }

    private static VirshVirtualMachineState ParseState(string state)
    {
        return state.ToLowerInvariant() switch
        {
            "running" => VirshVirtualMachineState.Running,
            "blocked" => VirshVirtualMachineState.Blocked,
            "paused" => VirshVirtualMachineState.Paused,
            "in shutdown" or "shutdown" => VirshVirtualMachineState.Shutdown,
            "shut off" or "shutoff" => VirshVirtualMachineState.Shutoff,
            "crashed" => VirshVirtualMachineState.Crashed,
            "pmsuspended" => VirshVirtualMachineState.PowerManagementSuspended,
            _ => VirshVirtualMachineState.Unspecified,
        };
    }

    private static Dictionary<string, string> ParseDomInfo(string output)
    {
        return output
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(':', 2, StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
    }
}

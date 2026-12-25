using Cluster.Images;
using Cluster.Interface;
using Cluster.Persistence;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record ReinstallVmCommand(
    string Name,
    string ExpectedUuid,
    string CreationId,
    string ImageVersionId,
    string ImageSha256,
    string BaseImage,
    CloudInitConfiguration CloudInit,
    bool Force,
    bool Start,
    bool ResetNvram);

public sealed record RecycleVmResult(
    string Name,
    string Uuid,
    string DeleteId,
    string OwnershipKind,
    string ManifestSha256);

public sealed record PurgeRecycledVmResult(
    string Name,
    string Uuid,
    string DeleteId,
    bool StorageRemoved,
    bool CanRelease);

// Coordinates reinstall, soft-delete recycle bin, restore, and exact-file purge.
// All operations share the per-VM lock and enforce delete protection and ownership checks.
public sealed class VirtualMachineLifecycleService(
    IOptions<Models.Options.ProvisioningOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    AgentIdentityStore? agentIdentityStore = null,
    IFullAdoptionStore? fullAdoptionStore = null,
    ProvisioningReceiptStore? provisioningReceiptStore = null,
    ImageTransferService? imageTransferService = null)
{
    private const string _recycleRootName = ".recycle-bin";
    private const string _manifestFileName = "recycle-manifest.json";
    private const string _savedXmlFileName = "recycled-domain.xml";
    private const string _payloadDirName = "payload";
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<VirshVirtualMachine> ReinstallAsync(ReinstallVmCommand command, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(command.Name);
        ProvisioningIdentity.RequireUuid(command.ExpectedUuid, nameof(command.ExpectedUuid));
        string canonicalUuid = Guid.Parse(command.ExpectedUuid).ToString("D");

        return await lockManager.RunAsync(
            command.Name,
            async token =>
            {
                await VirtualMachineProvisioner.ProvisionLock.WaitAsync(token);
                try
                {
                    return await ReinstallLockedAsync(command, canonicalUuid, token);
                }
                finally
                {
                    VirtualMachineProvisioner.ProvisionLock.Release();
                }
            },
            cancellationToken);
    }

    public async Task<RecycleVmResult> MoveToRecycleBinAsync(string name, string expectedUuid, string deleteId, bool force, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ProvisioningIdentity.RequireId(deleteId, nameof(deleteId));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            token => MoveToRecycleBinLockedAsync(name, canonicalUuid, deleteId, force, token),
            cancellationToken);
    }

    public async Task<VirshVirtualMachine> RestoreFromRecycleBinAsync(string name, string expectedUuid, string deleteId, bool start, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ProvisioningIdentity.RequireId(deleteId, nameof(deleteId));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            token => RestoreFromRecycleBinLockedAsync(name, canonicalUuid, deleteId, start, token),
            cancellationToken);
    }

    public async Task<PurgeRecycledVmResult> PurgeRecycledAsync(string name, string expectedUuid, string deleteId, string? creationId, bool deleteStorage, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ProvisioningIdentity.RequireId(deleteId, nameof(deleteId));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            token => PurgeRecycledLockedAsync(name, canonicalUuid, deleteId, creationId, deleteStorage, token),
            cancellationToken);
    }

    private async Task<VirshVirtualMachine> ReinstallLockedAsync(ReinstallVmCommand command, string uuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine domain = await virshClient.GetVirtualMachineAsync(command.Name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(command.Name);
        if (!string.Equals(domain.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match the expected domain.");
        }

        VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(uuid, cancellationToken);
        if (ownership != VirtualMachineOwnership.Full)
        {
            throw new InvalidOperationException("Reinstall is supported only for natively managed virtual machines.");
        }

        VirshDomainXml definition = await virshClient.DumpXmlAsync(uuid, inactive: true, cancellationToken);
        VmOperationsPolicy.RequireDeletionAllowed(definition.Xml, command.Name, uuid);
        if (await virshClient.HasDomainSnapshotsAsync(uuid, cancellationToken))
        {
            throw new InvalidOperationException("Libvirt domain snapshots prevent reinstalling this virtual machine.");
        }

        XDocument document = XDocument.Parse(definition.Xml, LoadOptions.None);
        XElement root = document.Root ?? throw new InvalidOperationException("The domain XML is invalid.");
        XElement? creationElement = root.Element("metadata")?.Elements(XName.Get("creation", "urn:kvmcontrol:creation")).SingleOrDefault();
        ProvisioningReceipt? receipt = null;
        if (creationElement is not null)
        {
            if (string.IsNullOrWhiteSpace(command.CreationId) || provisioningReceiptStore is null)
            {
                throw new InvalidOperationException("A tracked virtual machine requires its durable creation receipt for reinstall.");
            }

            receipt = await provisioningReceiptStore.GetAsync(command.CreationId, cancellationToken)
                ?? throw new InvalidOperationException("The durable creation receipt was not found.");
            if (agentIdentityStore is not null)
            {
                ProvisioningReceiptStore.RequireMatch(receipt, command.Name, uuid, agentIdentityStore.AgentId);
            }

            VirtualMachineProvisioner.RequireCreationMetadata(definition.Xml, receipt);
            if (imageTransferService is not null)
            {
                await imageTransferService.VerifyReplicaAsync(command.ImageVersionId, receipt.AgentId, command.ImageSha256, command.BaseImage, cancellationToken);
            }
        }

        Models.Options.ProvisioningOptions configuration = options.Value;
        string baseImage = VirtualMachineProvisioner.ResolveBaseImage(configuration.BaseImageDirectory, command.BaseImage);
        string vmDir = GetManagedVmDirectory(command.Name);
        EnsureOrdinaryDirectory(vmDir);
        VerifyManagedMarker(vmDir, uuid);

        XElement? nic = root.Element("devices")?.Elements("interface").FirstOrDefault();
        string mac = nic?.Element("mac")?.Attribute("address")?.Value
            ?? throw new InvalidOperationException("The virtual machine NIC MAC address could not be determined.");
        string bridge = nic?.Element("source")?.Attribute("bridge")?.Value
            ?? throw new InvalidOperationException("The virtual machine bridge could not be determined.");

        CloudInitConfiguration effectiveCloudInit = string.IsNullOrWhiteSpace(command.CloudInit.Ipv4Address)
            ? command.CloudInit with { Ipv4Address = creationElement?.Attribute("ipv4")?.Value ?? "dhcp" }
            : command.CloudInit;

        VirtualMachineProvisionRequest synthRequest = new(
            command.Name,
            Math.Max(domain.MemoryMiB, 512),
            Math.Max(domain.VirtualCpuCount, 1),
            command.BaseImage,
            bridge,
            mac,
            effectiveCloudInit,
            command.Start);
        VirtualMachineProvisioner.ValidateRequest(synthRequest);

        if (domain.State != VirshVirtualMachineState.Shutoff)
        {
            if (!command.Force)
            {
                throw new InvalidOperationException("Virtual machine must be shut off before reinstall, or force must be enabled.");
            }

            await virshClient.ChangePowerStateAsync(uuid, VirshPowerAction.ForceOff, cancellationToken);
        }

        VirshVirtualMachine rechecked = await virshClient.GetDomainAsync(command.Name, cancellationToken)
            ?? throw new InvalidOperationException("The virtual machine disappeared before reinstall.");
        if (!string.Equals(rechecked.Uuid, uuid, StringComparison.OrdinalIgnoreCase) || rechecked.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("The virtual machine identity or state changed before reinstall.");
        }

        string diskPath = Path.Combine(vmDir, "disk.qcow2");
        string cloudInitPath = Path.Combine(vmDir, "cloud-init.iso");
        string tempDiskPath = Path.Combine(vmDir, $"disk.qcow2.reinstall-{Guid.NewGuid():N}");
        string tempCloudInitPath = Path.Combine(vmDir, $"cloud-init.iso.reinstall-{Guid.NewGuid():N}");
        string tempXmlPath = Path.Combine(vmDir, $"domain.xml.reinstall-{Guid.NewGuid():N}");
        string varsPath = Path.Combine(vmDir, "OVMF_VARS.fd");

        try
        {
            await VirtualMachineProvisioner.RunAsync("qemu-img", ["create", "-f", "qcow2", "-b", baseImage, "-F", "qcow2", tempDiskPath], cancellationToken);
            VirtualMachineProvisioner.SetFilePermissions(tempDiskPath);
            VirtualMachineProvisioner.CreateCloudInitImage(tempCloudInitPath, synthRequest);
            VirtualMachineProvisioner.SetFilePermissions(tempCloudInitPath);

            if (command.ResetNvram && File.Exists(configuration.OvmfVarsTemplatePath))
            {
                string tempVarsPath = Path.Combine(vmDir, $"OVMF_VARS.fd.reinstall-{Guid.NewGuid():N}");
                File.Copy(configuration.OvmfVarsTemplatePath, tempVarsPath, overwrite: true);
                VirtualMachineProvisioner.SetFilePermissions(tempVarsPath);
                File.Move(tempVarsPath, varsPath, overwrite: true);
            }

            File.Move(tempDiskPath, diskPath, overwrite: true);
            File.Move(tempCloudInitPath, cloudInitPath, overwrite: true);

            if (creationElement is not null)
            {
                string networkSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(VirtualMachineProvisioner.CreateNetworkConfig(synthRequest))));
                if (!string.IsNullOrWhiteSpace(command.ImageVersionId))
                {
                    creationElement.SetAttributeValue("imageVersionId", command.ImageVersionId);
                }

                if (!string.IsNullOrWhiteSpace(command.ImageSha256))
                {
                    creationElement.SetAttributeValue("imageSha256", command.ImageSha256.ToLowerInvariant());
                }

                creationElement.SetAttributeValue("ipv4", effectiveCloudInit.Ipv4Address);
                creationElement.SetAttributeValue("networkSha256", networkSha);

                await File.WriteAllTextAsync(tempXmlPath, document.ToString(SaveOptions.DisableFormatting), new UTF8Encoding(false), cancellationToken);
                VirtualMachineProvisioner.SetFilePermissions(tempXmlPath);
                await virshClient.DefineAsync(tempXmlPath, cancellationToken);
                File.Move(tempXmlPath, Path.Combine(vmDir, "domain.xml"), overwrite: true);

                if (receipt is not null && provisioningReceiptStore is not null && !string.IsNullOrWhiteSpace(command.ImageVersionId) && !string.IsNullOrWhiteSpace(command.ImageSha256))
                {
                    await provisioningReceiptStore.UpdateImageAsync(receipt, command.ImageVersionId, command.ImageSha256, cancellationToken);
                }
            }
            else if (RescueModeXml.Read(definition.Xml, command.Name, uuid).Enabled)
            {
                string exited = RescueModeXml.Exit(definition.Xml, command.Name, uuid);
                await File.WriteAllTextAsync(tempXmlPath, exited, new UTF8Encoding(false), cancellationToken);
                VirtualMachineProvisioner.SetFilePermissions(tempXmlPath);
                await virshClient.DefineAsync(tempXmlPath, cancellationToken);
            }

            if (command.Start)
            {
                await virshClient.ChangePowerStateAsync(uuid, VirshPowerAction.Start, cancellationToken);
            }

            return await virshClient.GetVirtualMachineAsync(uuid, cancellationToken)
                ?? throw new InvalidOperationException("Virtual machine could not be verified after reinstall.");
        }
        finally
        {
            TryDeleteFile(tempDiskPath);
            TryDeleteFile(tempCloudInitPath);
            TryDeleteFile(tempXmlPath);
        }
    }

    private async Task<RecycleVmResult> MoveToRecycleBinLockedAsync(string name, string uuid, string deleteId, bool force, CancellationToken cancellationToken)
    {
        VirshVirtualMachine domain = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (!string.Equals(domain.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match the expected domain.");
        }

        VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(uuid, cancellationToken);
        if (ownership is not (VirtualMachineOwnership.Full or VirtualMachineOwnership.AdoptedFull))
        {
            throw new InvalidOperationException("Recycle bin is supported only for natively managed or full-adopted virtual machines.");
        }

        VirshDomainXml inactive = await virshClient.DumpXmlAsync(uuid, inactive: true, cancellationToken);
        VmOperationsPolicy.RequireDeletionAllowed(inactive.Xml, name, uuid);
        if (await virshClient.HasDomainSnapshotsAsync(uuid, cancellationToken))
        {
            throw new InvalidOperationException("Libvirt domain snapshots prevent moving this virtual machine to the recycle bin.");
        }

        FullAdoptionManifest? adoptedManifest = null;
        if (ownership == VirtualMachineOwnership.AdoptedFull)
        {
            if (fullAdoptionStore is null)
            {
                throw new InvalidOperationException("The full adoption store is unavailable.");
            }

            string? liveXml = domain.State == VirshVirtualMachineState.Shutoff
                ? null
                : (await virshClient.DumpXmlAsync(uuid, inactive: false, cancellationToken)).Xml;
            adoptedManifest = await FullAdoptionSafety.VerifyAsync(name, domain, inactive.Xml, liveXml, fullAdoptionStore, virshClient, options.Value, requireActive: true, cancellationToken);
        }

        string entryDir = GetRecycleEntryDirectory(deleteId);
        if (Directory.Exists(entryDir))
        {
            throw new InvalidOperationException("A recycle bin entry with the same identifier already exists.");
        }

        if (domain.State != VirshVirtualMachineState.Shutoff)
        {
            if (!force)
            {
                throw new InvalidOperationException("Virtual machine must be shut off before recycling, or force must be enabled.");
            }

            await virshClient.ChangePowerStateAsync(uuid, VirshPowerAction.ForceOff, cancellationToken);
        }

        VirshVirtualMachine rechecked = await virshClient.GetDomainAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("The virtual machine disappeared before recycling.");
        if (!string.Equals(rechecked.Uuid, uuid, StringComparison.OrdinalIgnoreCase) || rechecked.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("The virtual machine identity or state changed before recycling.");
        }

        string ownershipKind = ownership == VirtualMachineOwnership.AdoptedFull ? "fullAdopted" : "managed";
        string vmDir = GetManagedVmDirectory(name);
        if (ownership == VirtualMachineOwnership.Full)
        {
            EnsureOrdinaryDirectory(vmDir);
            VerifyManagedMarker(vmDir, uuid);
        }

        string recycleRoot = GetRecycleRootDirectory();
        Directory.CreateDirectory(recycleRoot);
        Directory.CreateDirectory(entryDir);

        string savedXmlPath = Path.Combine(entryDir, _savedXmlFileName);
        await File.WriteAllTextAsync(savedXmlPath, inactive.Xml, new UTF8Encoding(false), cancellationToken);
        VirtualMachineProvisioner.SetFilePermissions(savedXmlPath);

        if (adoptedManifest is not null)
        {
            await fullAdoptionStore!.SetStatusAsync(adoptedManifest.Uuid, adoptedManifest.AdoptionId, "active", "recycled", cancellationToken);
        }

        if (!await virshClient.UndefinePreservingNvramIfUuidMatchesAsync(name, uuid, cancellationToken))
        {
            if (adoptedManifest is not null)
            {
                await fullAdoptionStore!.SetStatusAsync(adoptedManifest.Uuid, adoptedManifest.AdoptionId, "recycled", "active", cancellationToken);
            }

            throw new InvalidOperationException("The expected virtual machine could not be undefined safely.");
        }

        string payloadDir = Path.Combine(entryDir, _payloadDirName);
        if (ownership == VirtualMachineOwnership.Full)
        {
            Directory.Move(vmDir, payloadDir);
        }

        RecycleManifest manifest = new(
            deleteId,
            name,
            uuid,
            ownershipKind,
            ownership == VirtualMachineOwnership.Full ? payloadDir : string.Empty,
            adoptedManifest?.AdoptionId,
            DateTimeOffset.UtcNow);
        string manifestJson = JsonSerializer.Serialize(manifest, _json);
        string manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifestJson)));
        string manifestPath = Path.Combine(entryDir, _manifestFileName);
        await File.WriteAllTextAsync(manifestPath, manifestJson, new UTF8Encoding(false), cancellationToken);
        VirtualMachineProvisioner.SetFilePermissions(manifestPath);

        return new RecycleVmResult(name, uuid, deleteId, ownershipKind, manifestSha256);
    }

    private async Task<VirshVirtualMachine> RestoreFromRecycleBinLockedAsync(string name, string uuid, string deleteId, bool start, CancellationToken cancellationToken)
    {
        string entryDir = GetRecycleEntryDirectory(deleteId);
        EnsureOrdinaryDirectory(entryDir);
        RecycleManifest manifest = ReadAndVerifyManifest(entryDir, deleteId, name, uuid);

        if (await virshClient.DomainExistsAsync(name, cancellationToken) || await virshClient.DomainExistsAsync(uuid, cancellationToken))
        {
            throw new InvalidOperationException("A domain with the same name or UUID already exists.");
        }

        string savedXmlPath = Path.Combine(entryDir, _savedXmlFileName);
        EnsureOrdinaryFile(savedXmlPath);

        if (manifest.OwnershipKind == "managed")
        {
            string vmDir = GetManagedVmDirectory(name);
            if (Directory.Exists(vmDir))
            {
                throw new InvalidOperationException("Target virtual machine storage directory already exists.");
            }

            string payloadDir = Path.Combine(entryDir, _payloadDirName);
            EnsureOrdinaryDirectory(payloadDir);
            VerifyManagedMarker(payloadDir, uuid);
            Directory.Move(payloadDir, vmDir);
            try
            {
                await virshClient.DefineAsync(savedXmlPath, cancellationToken);
            }
            catch
            {
                if (Directory.Exists(vmDir) && !Directory.Exists(payloadDir))
                {
                    Directory.Move(vmDir, payloadDir);
                }

                throw;
            }
        }
        else if (manifest.OwnershipKind == "fullAdopted")
        {
            if (fullAdoptionStore is null || string.IsNullOrWhiteSpace(manifest.AdoptionId))
            {
                throw new InvalidOperationException("The full adoption store is unavailable.");
            }

            FullAdoptionManifest adopted = await fullAdoptionStore.GetAsync(uuid, cancellationToken)
                ?? throw new InvalidOperationException("The adopted manifest could not be found.");
            foreach (FullAdoptionResource resource in adopted.Resources.Where(item => item.Managed))
            {
                if (AdoptionFileIdentity.Read(resource.Path) != resource.Identity)
                {
                    throw new InvalidOperationException("Adopted storage identity changed while in recycle bin.");
                }
            }

            await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "recycled", "active", cancellationToken);
            try
            {
                await virshClient.DefineAsync(savedXmlPath, cancellationToken);
            }
            catch
            {
                await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "active", "recycled", cancellationToken);
                throw;
            }
        }
        else
        {
            throw new InvalidOperationException("Unsupported recycle bin ownership kind.");
        }

        if (start)
        {
            await virshClient.ChangePowerStateAsync(uuid, VirshPowerAction.Start, cancellationToken);
        }

        TryDeleteFile(Path.Combine(entryDir, _manifestFileName));
        TryDeleteFile(savedXmlPath);
        TryDeleteEmptyDirectory(entryDir);

        return await virshClient.GetVirtualMachineAsync(uuid, cancellationToken)
            ?? throw new InvalidOperationException("Virtual machine could not be verified after restore.");
    }

    private async Task<PurgeRecycledVmResult> PurgeRecycledLockedAsync(string name, string uuid, string deleteId, string? creationId, bool deleteStorage, CancellationToken cancellationToken)
    {
        string entryDir = GetRecycleEntryDirectory(deleteId);
        if (!Directory.Exists(entryDir))
        {
            bool absent = !await virshClient.DomainExistsAsync(name, cancellationToken) && !await virshClient.DomainExistsAsync(uuid, cancellationToken);
            return new PurgeRecycledVmResult(name, uuid, deleteId, true, absent);
        }

        EnsureOrdinaryDirectory(entryDir);
        RecycleManifest manifest = ReadAndVerifyManifest(entryDir, deleteId, name, uuid);

        bool storageRemoved = !deleteStorage;
        if (deleteStorage)
        {
            if (manifest.OwnershipKind == "managed")
            {
                string payloadDir = Path.Combine(entryDir, _payloadDirName);
                if (Directory.Exists(payloadDir))
                {
                    EnsureOrdinaryDirectory(payloadDir);
                    VerifyManagedMarker(payloadDir, uuid);
                    Directory.Delete(payloadDir, recursive: true);
                }

                storageRemoved = true;
            }
            else if (manifest.OwnershipKind == "fullAdopted")
            {
                if (fullAdoptionStore is null || string.IsNullOrWhiteSpace(manifest.AdoptionId))
                {
                    throw new InvalidOperationException("The full adoption store is unavailable.");
                }

                FullAdoptionManifest adopted = await fullAdoptionStore.GetAsync(uuid, cancellationToken)
                    ?? throw new InvalidOperationException("The adopted manifest could not be found.");
                await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "recycled", "deleting", cancellationToken);
                foreach (FullAdoptionResource resource in adopted.Resources.Where(item => item.Managed))
                {
                    if (AdoptionFileIdentity.Read(resource.Path) != resource.Identity
                        || await virshClient.HasExternalDomainReferenceAsync(resource.Path, uuid, cancellationToken))
                    {
                        throw new InvalidOperationException("Adopted storage changed during purge; remaining files are preserved.");
                    }

                    File.Delete(resource.Path);
                }

                await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "deleting", "deleted", cancellationToken);
                storageRemoved = true;
            }
            else
            {
                throw new InvalidOperationException("Unsupported recycle bin ownership kind.");
            }
        }
        else if (manifest.OwnershipKind == "fullAdopted" && fullAdoptionStore is not null && !string.IsNullOrWhiteSpace(manifest.AdoptionId))
        {
            await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "recycled", "deleting", cancellationToken);
            await fullAdoptionStore.SetStatusAsync(uuid, manifest.AdoptionId, "deleting", "deleted", cancellationToken);
        }

        TryDeleteFile(Path.Combine(entryDir, _manifestFileName));
        TryDeleteFile(Path.Combine(entryDir, _savedXmlFileName));
        TryDeleteEmptyDirectory(entryDir);

        bool domainAbsent = !await virshClient.DomainExistsAsync(name, cancellationToken)
            && !await virshClient.DomainExistsAsync(uuid, cancellationToken);
        bool canRelease = domainAbsent && storageRemoved;

        if (!string.IsNullOrWhiteSpace(creationId) && provisioningReceiptStore is not null)
        {
            ProvisioningReceipt? receipt = await provisioningReceiptStore.GetAsync(creationId, cancellationToken);
            if (receipt is not null && receipt.State == ProvisioningReceiptState.Created)
            {
                ProvisioningReceipt deleting = await provisioningReceiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Deleting, false, null, deleteId, cancellationToken);
                await provisioningReceiptStore.TransitionAsync(
                    deleting,
                    domainAbsent ? ProvisioningReceiptState.Deleted : ProvisioningReceiptState.Unknown,
                    canRelease,
                    domainAbsent ? (canRelease ? null : "StorageRetained") : "DomainAbsenceUnconfirmed",
                    deleteId,
                    cancellationToken);
            }
        }

        return new PurgeRecycledVmResult(name, uuid, deleteId, storageRemoved, canRelease);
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

    private string GetRecycleRootDirectory()
    {
        string root = Path.GetFullPath(options.Value.VirtualMachineDirectory);
        return Path.GetFullPath(Path.Combine(root, _recycleRootName));
    }

    private string GetRecycleEntryDirectory(string deleteId)
    {
        string recycleRoot = GetRecycleRootDirectory();
        string dir = Path.GetFullPath(Path.Combine(recycleRoot, deleteId));
        if (!dir.StartsWith(recycleRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Recycle bin path escapes the managed root.");
        }

        return dir;
    }

    private static RecycleManifest ReadAndVerifyManifest(string entryDir, string deleteId, string name, string uuid)
    {
        string manifestPath = Path.Combine(entryDir, _manifestFileName);
        EnsureOrdinaryFile(manifestPath);
        RecycleManifest manifest = JsonSerializer.Deserialize<RecycleManifest>(File.ReadAllText(manifestPath), _json)
            ?? throw new InvalidOperationException("The recycle bin manifest is invalid.");
        if (manifest.DeleteId != deleteId || manifest.Name != name || !string.Equals(manifest.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The recycle bin manifest identity does not match.");
        }

        return manifest;
    }

    private static void VerifyManagedMarker(string directory, string expectedUuid)
    {
        string markerPath = Path.Combine(directory, VirtualMachineProvisioner.ManagedMarkerFileName);
        EnsureOrdinaryFile(markerPath);
        string marker = File.ReadAllText(markerPath).Trim();
        if (!Guid.TryParse(marker, out _) || !string.Equals(marker, expectedUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Virtual machine storage ownership marker does not match.");
        }
    }

    private static void EnsureOrdinaryDirectory(string path)
    {
        DirectoryInfo info = new(path);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Expected an ordinary managed directory without symbolic links.");
        }
    }

    private static void EnsureOrdinaryFile(string path)
    {
        FileInfo info = new(path);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Expected an ordinary managed file without symbolic links.");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed record RecycleManifest(
        string DeleteId,
        string Name,
        string Uuid,
        string OwnershipKind,
        string StoragePath,
        string? AdoptionId,
        DateTimeOffset RecycledAt);
}

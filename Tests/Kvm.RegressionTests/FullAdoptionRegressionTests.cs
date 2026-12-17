extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Persistence;
using ClusterApp::Cluster.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;

namespace Kvm.RegressionTests;

public static class FullAdoptionRegressionTests
{
    private const string _name = "external-guest";
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _otherUuid = "22222222-2222-4222-8222-222222222222";
    private const ulong _gib = 1024UL * 1024 * 1024;

    public static async Task RunFullAdoptionRegressionTestsAsync()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            await VerifyAdoptionAndResizeAsync();
            await VerifySelectiveDeletionAsync();
            await VerifyIdentityChangesAsync();
            await VerifyLinkedAndProtectedStorageAsync();
            await VerifyVolumeReferencesAsync();
            await VerifySnapshotReferencesAsync();
            await VerifyNoncanonicalRetainedPathsAsync();
            await VerifyMissingManifestAsync();
            Console.WriteLine("PASS full adoption files: preview, upgrade, readback, retries, storage boundaries, resize, VNC and exact-file deletion");
        }
        else
        {
            Console.WriteLine("SKIP full adoption file tests: file identity is supported on Linux and Windows.");
        }

        await DatabaseFixture.RunAsync("full adoption", VerifyDatabaseStoreAsync);
    }

    private static async Task VerifyAdoptionAndResizeAsync()
    {
        using AdoptionFixture fixture = new();
        string disk = fixture.CreateImage("external/boot.qcow2", "qcow2");
        string data = fixture.CreateImage("external/data.raw", "raw");
        string nvram = fixture.CreateFile("external/vars.fd");
        fixture.Guest.AttachDisk("sda", disk, "qcow2", boot: true);
        fixture.Guest.AttachDisk("vda", data, "raw");
        fixture.Guest.AttachNvram(nvram, fixture.CreateFile("images/vars-template.fd"));
        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.FullEligible && preview.Storage?.Count == 3, "A preview should describe the external qcow2, raw disk and NVRAM.");
        Assert(
            GetStorage(preview, "sda") is { File: "boot.qcow2", Managed: true, CanResize: true }
            && GetStorage(preview, "vda") is { File: "data.raw", Managed: true, CanResize: true }
            && GetStorage(preview, "nvram") is { File: "vars.fd", Managed: true, CanResize: false },
            "Preview should expose safe storage with file names and per-resource capabilities.");
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview, uuid: _otherUuid), "a stale UUID");
        fixture.Guest.PersistentXml.SetElementValue("vcpu", 5);
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview), "a stale configuration fingerprint after a persistent CPU change");
        fixture.Guest.PersistentXml.SetElementValue("vcpu", 4);
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview with { StorageFingerprint = DifferentHash(preview.StorageFingerprint) }), "a stale storage fingerprint");
        Assert(fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 0, "Stale requests must fail before durable preparation or host mutation.");

        VirtualMachineAdoptionService withoutStore = fixture.CreateAdoptionService(durable: false);
        VirtualMachineAdoptionPreview fallback = await withoutStore.GetPreviewAsync(_name, CancellationToken.None);
        Assert(fallback.Candidate.Eligible && !fallback.FullEligible, "Without durable storage the configuration-only adoption path remains available.");
        await ExpectRejectionAsync(() => AdoptFullAsync(withoutStore, preview), "full adoption without a durable store");
        VirshVirtualMachine configOnly = await adoption.AdoptAsync(_name, _uuid, preview.ConfigurationFingerprint, CancellationToken.None);
        Assert(configOnly is { Uuid: _uuid, ConfigOnly: true, FullAdopted: false } && fixture.Store.Manifest is null, "Configuration-only adoption should preserve UUID without claiming storage.");
        VirshVirtualMachineConfig configOnlyConfiguration = await fixture.CreateConfigurationManager().GetConfigAsync(_name, CancellationToken.None);
        Assert(configOnlyConfiguration is { ConfigOnly: true, SystemDisk: null }, "Configuration-only adoption should not expose an adopted system disk.");
        await ExpectRejectionAsync(() => fixture.CreateConfigurationManager().ResizeSystemDiskAsync(_name, 10, CancellationToken.None), "configuration-only disk resize");
        await ExpectRejectionAsync(() => fixture.CreateProvisioner().DeleteAsync(_name, force: true, deleteStorage: false, CancellationToken.None), "configuration-only undefine");
        await ExpectRejectionAsync(() => fixture.CreateProvisioner().DeleteAsync(_name, force: true, deleteStorage: true, CancellationToken.None), "configuration-only storage deletion");
        Assert(fixture.Host.Mutations.Count == 1 && fixture.Host.Domains.ContainsKey(_name) && new[] { disk, data, nvram }.All(File.Exists), "Configuration-only write restrictions must preserve the domain and all storage.");
        fixture.Guest.Start();
        string liveXml = fixture.Guest.GetLiveXml().ToString();
        VirtualMachineAdoptionPreview upgrade = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(upgrade.Candidate.VirtualMachine.ConfigOnly && upgrade.FullEligible, "A configuration-only guest should get a fresh full-adoption preview.");

        fixture.Host.ApplyMetadata = false;
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, upgrade), "an acknowledged metadata write missing from readback");
        FullAdoptionManifest prepared = fixture.Store.Manifest ?? throw new InvalidOperationException("Full adoption must record the manifest before writing metadata.");
        Assert(prepared.Status == "prepared" && VirtualMachineOwnershipPolicy.GetOwnership(fixture.Guest.PersistentXml.ToString()) == VirtualMachineOwnership.ConfigurationOnly, "A failed readback must leave the manifest prepared.");
        fixture.Host.ApplyMetadata = true;
        fixture.ReopenStore();
        FullAdoptionManifest? restored = await fixture.Store.GetAsync(_uuid, CancellationToken.None);
        Assert(
            restored is { Status: "prepared", Uuid: _uuid } && restored.AdoptionId == prepared.AdoptionId && restored.Resources.SequenceEqual(prepared.Resources),
            "A new store instance must recover the prepared manifest by UUID.");
        VirtualMachineAdoptionService restarted = fixture.CreateAdoptionService();
        VirshVirtualMachine full = await AdoptFullAsync(restarted, upgrade);
        Assert(full is { Uuid: _uuid, FullAdopted: true, ConfigOnly: false } && fixture.Guest.GetLiveXml().ToString() == liveXml, "Upgrade preserves the UUID and running XML.");
        FullAdoptionManifest active = fixture.Store.Manifest ?? throw new InvalidOperationException("Full adoption must retain its manifest.");
        XElementMarker marker = VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(fixture.Guest.PersistentXml.ToString());
        Assert(
            active is { Status: "active", Uuid: _uuid, Name: _name } && active.AdoptionId == prepared.AdoptionId && active.AdoptionId == marker.AdoptionId
            && active.StorageFingerprint == marker.StorageFingerprint && active.StorageFingerprint == upgrade.StorageFingerprint
            && active.Resources.Where(resource => resource.Managed).Select(resource => resource.Path).ToHashSet().SetEquals([disk, data, nvram]),
            "Recovery must activate the same prepared UUID and exact file manifest reflected in the marker.");
        Assert(fixture.Host.Mutations.Count == 3 && fixture.Host.Mutations.All(command => command[0] == "metadata"), "Adoption and upgrade must use persistent metadata as their only host mutation.");
        fixture.ReopenStore();
        restarted = fixture.CreateAdoptionService();
        VirshVirtualMachine retry = await AdoptFullAsync(restarted, upgrade);
        Assert(retry is { Uuid: _uuid, FullAdopted: true } && fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 3, "An active matching retry after restart should avoid manifest preparation and metadata writes.");
        await ExpectRejectionAsync(() => AdoptFullAsync(restarted, upgrade with { StorageFingerprint = DifferentHash(upgrade.StorageFingerprint) }), "a stale storage fingerprint on retry");

        VirtualMachineConfigurationManager manager = fixture.CreateConfigurationManager();
        VirshVirtualMachineConfig configuration = await manager.GetConfigAsync(_name, CancellationToken.None);
        Assert(configuration.FullAdopted && configuration.SystemDisk is { Target: "sda", File: "boot.qcow2", SizeGiB: 8, CanResize: true, Adopted: true }, "The configured boot target should take precedence over a separate vda disk.");
        int mutationCount = fixture.Host.Mutations.Count;
        await ExpectRejectionAsync(() => manager.ResizeSystemDiskAsync(_name, 7, CancellationToken.None), "disk shrink");
        await ExpectRejectionAsync(() => manager.ResizeSystemDiskAsync(_name, 8, CancellationToken.None), "resize to the same capacity");
        fixture.Host.Images[disk].HasSnapshots = true;
        await ExpectRejectionAsync(() => manager.ResizeSystemDiskAsync(_name, 10, CancellationToken.None), "resize after disk snapshots appear");
        fixture.Host.Images[disk].HasSnapshots = false;
        Assert(fixture.Host.Mutations.Count == mutationCount, "Unsafe resize requests must never issue a write command.");
        VirshVirtualMachineSystemDisk grown = await manager.ResizeSystemDiskAsync(_name, 10, CancellationToken.None);
        Assert(
            grown is { Target: "sda", SizeGiB: 10, Adopted: true } && fixture.Host.Images[data].SizeBytes == 8 * _gib
            && fixture.Host.Mutations[^1].SequenceEqual(["blockresize", _uuid, "sda", (10 * _gib).ToString(CultureInfo.InvariantCulture) + "B"]),
            "Live growth should resize the verified UUID and boot target while preserving the other disk.");

        VncConsoleService console = new(Options.Create(new VncOptions()), fixture.Host.CreateClient());
        fixture.Guest.PersistentXml.Element("metadata")!.Element(XName.Get("managed", VirtualMachineOwnershipPolicy.Namespace))!
            .SetAttributeValue("storage-fingerprint", DifferentHash(fixture.Store.Manifest!.StorageFingerprint));
        int monitorCalls = fixture.Host.Mutations.Count(command => command[0] == "qemu-monitor-command");
        await ExpectRejectionAsync(() => console.OpenAsync(_name, CancellationToken.None), "VNC open after a full-adoption marker fingerprint change");

        Assert(fixture.Host.Mutations.Count(command => command[0] == "qemu-monitor-command") == monitorCalls, "VNC password mutation must not occur when the full marker differs from its durable manifest.");
        fixture.Guest.PersistentXml.Element("metadata")!.Elements(XName.Get("managed", VirtualMachineOwnershipPolicy.Namespace)).Remove();
        fixture.Guest.PersistentXml.Element("metadata")!.Add(XElement.Parse(VirtualMachineOwnershipPolicy.CreateFullAdoptionMarker(_uuid, active.AdoptionId, active.StorageFingerprint)));
        VncConsoleOpenResult session = await console.OpenAsync(_name, CancellationToken.None);
        Assert(
            session.SessionId.Length > 0 && session.Password.Length == 8
            && fixture.Host.Mutations.Count(command => command[0] == "qemu-monitor-command") == 2,
            "A running full-adopted guest with VNC already configured should get a console session.");

        VirtualMachineProvisioner provisioner = fixture.CreateProvisioner();
        mutationCount = fixture.Host.Mutations.Count;
        await ExpectRejectionAsync(() => provisioner.DeleteAsync(_name, force: false, deleteStorage: false, CancellationToken.None), "deletion of a running guest without force");
        Assert(fixture.Host.Mutations.Count == mutationCount && fixture.Store.Manifest?.Status == "active", "Refusing an unforced delete should leave the guest and manifest unchanged.");
        await provisioner.DeleteAsync(_name, force: true, deleteStorage: false, CancellationToken.None);
        Assert(fixture.Host.Mutations[^2].SequenceEqual(["destroy", _uuid]) && fixture.Host.Mutations[^1].SequenceEqual(["undefine", _uuid, "--keep-nvram"]), "Forced deletion should destroy and undefine only the verified UUID, explicitly preserving NVRAM at undefine.");
        Assert(
            !fixture.Host.Domains.ContainsKey(_name) && fixture.Store.Manifest?.Status == "deleted"
            && File.Exists(disk) && File.Exists(data) && File.Exists(nvram),
            "deleteStorage=false should remove the domain while preserving both disks and NVRAM.");
    }

    private static async Task VerifySelectiveDeletionAsync()
    {
        using AdoptionFixture fixture = new();
        string ownedDisk = fixture.CreateImage("external/owned.qcow2", "qcow2");
        string ownedRaw = fixture.CreateImage("external/owned.raw", "raw");
        string nvram = fixture.CreateFile("external/vars.fd");
        string shared = fixture.CreateImage("external/shared.raw", "raw");
        string backing = fixture.CreateImage("external/other-backing.qcow2", "qcow2");
        string consumer = fixture.CreateImage("external/other-overlay.qcow2", "qcow2", backing);
        string baseImage = fixture.CreateImage("images/approved.qcow2", "qcow2");
        string overlay = fixture.CreateImage("external/overlay.qcow2", "qcow2", baseImage);
        string symbolicLink = Path.Combine(Path.GetDirectoryName(overlay) ?? throw new InvalidOperationException("Missing fixture directory."), "symbolic.qcow2");
        bool hasSymbolicLink = TryCreateSymbolicLink(symbolicLink, overlay);
        if (hasSymbolicLink)
        {
            fixture.Host.Images.Add(symbolicLink, new FakeImage("qcow2", [symbolicLink, baseImage]));
            fixture.Guest.AttachDisk("vdg", symbolicLink, "qcow2");
        }

        string sentinel = fixture.CreateFile("external/unrelated.txt");
        string legacySentinel = fixture.CreateFile($"provisioned/{_name}/unrelated.txt");
        string legacyMarker = fixture.CreateFile($"provisioned/{_name}/.managed-by-kvmcontrol");
        File.WriteAllText(legacyMarker, _uuid);
        fixture.Guest.AttachDisk("vda", ownedDisk, "qcow2");
        fixture.Guest.AttachDisk("vdb", ownedRaw, "raw");
        fixture.Guest.AttachDisk("vdc", shared, "raw");
        fixture.Guest.AttachDisk("vdd", backing, "qcow2");
        fixture.Guest.AttachDisk("vde", overlay, "qcow2");
        fixture.Guest.AttachDisk("vdf", baseImage, "qcow2");
        fixture.Guest.AttachNvram(nvram);
        FakeDomain other = new("other-guest", _otherUuid);
        other.AttachDisk("vda", shared, "raw");
        other.AttachDisk("vdb", consumer, "qcow2");
        fixture.Host.Domains.Add(other.Name, other);

        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.FullEligible && GetStorage(preview, "vda").Managed && GetStorage(preview, "vdb").Managed && GetStorage(preview, "nvram").Managed, $"Exclusive files should remain eligible when other disk attachments cannot be owned. Reason: {preview.FullReason}. Details: {string.Join("; ", preview.Storage?.Select(item => item.Target + ":" + item.Reason) ?? [])}");
        foreach (string target in new[] { "vdc", "vdd", "vde", "vdf" })
        {
            Assert(GetStorage(preview, target) is { Managed: false, CanResize: false, Reason.Length: > 0 }, $"Unsafe attachment {target} should be explicitly retained.");
        }

        if (hasSymbolicLink)
        {
            Assert(GetStorage(preview, "vdg") is { Managed: false, CanResize: false, Reason.Length: > 0 }, "The symbolic link should be explicitly retained.");
        }

        await AdoptFullAsync(adoption, preview);
        FullAdoptionManifest manifest = fixture.Store.Manifest ?? throw new InvalidOperationException("A successful adoption must persist its manifest.");
        Assert(manifest.Resources.Where(resource => resource.Managed).Select(resource => resource.Path).ToHashSet().SetEquals([ownedDisk, ownedRaw, nvram]), "Only exact, exclusive files may be entered as owned in the manifest.");

        other.AttachDisk("vdc", ownedDisk, "qcow2");
        other.Start();
        other.PersistentXml.Element("devices")!.Elements("disk").Last().Remove();
        await VerifyStorageMutationRejectedAsync(fixture, "a new reference in another guest's live XML");
        other.Running = false;

        fixture.ReopenStore();
        VirtualMachineProvisioner provisioner = fixture.CreateProvisioner();
        await provisioner.DeleteAsync(_name, force: false, deleteStorage: true, CancellationToken.None);
        Assert(fixture.Host.Mutations[^1].SequenceEqual(["undefine", _uuid, "--keep-nvram"]) && fixture.Store.Manifest?.Status == "deleted", "Storage deletion should use the UUID and --keep-nvram and commit the terminal state.");
        Assert(!File.Exists(ownedDisk) && !File.Exists(ownedRaw) && !File.Exists(nvram), "deleteStorage=true should remove exactly the owned external files, including NVRAM.");
        Assert(
            new[] { shared, backing, consumer, baseImage, overlay, sentinel, legacySentinel, legacyMarker }.All(File.Exists)
            && (!hasSymbolicLink || File.Exists(symbolicLink))
            && Directory.Exists(Path.GetDirectoryName(ownedDisk)) && fixture.Host.Domains.ContainsKey(other.Name),
            "Storage deletion must preserve retained files, links and the containing directory, the unrelated managed-directory marker, and the other guest.");
        int mutationCount = fixture.Host.Mutations.Count;
        await fixture.CreateProvisioner().DeleteAsync(_name, force: true, deleteStorage: true, CancellationToken.None);
        Assert(fixture.Host.Mutations.Count == mutationCount && File.Exists(legacySentinel), "Retrying a deleted manifest must not fall through to recursive name-based storage cleanup.");
    }

    private static async Task VerifyIdentityChangesAsync()
    {
        using AdoptionFixture fixture = new();
        string disk = fixture.CreateImage("external/replaceable.raw", "raw");
        fixture.Guest.AttachDisk("vda", disk, "raw");
        fixture.Guest.Start();
        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview stale = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        string original = disk + ".preview-original";
        File.Move(disk, original);
        File.WriteAllText(disk, "replacement before confirmation");
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, stale), "a replacement file at the previewed path");
        Assert(fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 0, "Storage identity changes should invalidate preview even when UUID, XML and path are unchanged.");

        await AdoptFullAsync(adoption, await adoption.GetPreviewAsync(_name, CancellationToken.None));
        string hardLink = disk + ".hard";
        if (TryCreateHardLink(hardLink, disk))
        {
            await VerifyStorageMutationRejectedAsync(fixture, "a hard link created after adoption");
            Assert(File.Exists(disk) && File.Exists(hardLink), "The disk and newly linked path must both survive.");
            File.Delete(hardLink);
        }

        string adoptedOriginal = disk + ".adopted-original";
        File.Move(disk, adoptedOriginal);
        File.WriteAllText(disk, "replacement after adoption");
        await VerifyStorageMutationRejectedAsync(fixture, "a replacement file after adoption");
        Assert(File.Exists(adoptedOriginal) && File.ReadAllText(disk) == "replacement after adoption", "Manifest identity mismatch should preserve the original file and its replacement.");
    }

    private static async Task VerifyStorageMutationRejectedAsync(AdoptionFixture fixture, string scenario)
    {
        int mutationCount = fixture.Host.Mutations.Count;
        bool wasRunning = fixture.Guest.Running;
        await ExpectRejectionAsync(() => fixture.CreateConfigurationManager().ResizeSystemDiskAsync(_name, 10, CancellationToken.None), $"resize against {scenario}");
        await ExpectRejectionAsync(() => fixture.CreateProvisioner().DeleteAsync(_name, force: true, deleteStorage: true, CancellationToken.None), $"deletion against {scenario}");
        Assert(
            fixture.Host.Mutations.Count == mutationCount && fixture.Store.Manifest?.Status == "active"
            && fixture.Host.Domains.ContainsKey(_name) && fixture.Guest.Running == wasRunning,
            $"Storage failure must precede power, resize, undefine and lifecycle changes for {scenario}.");
    }

    private static async Task VerifyLinkedAndProtectedStorageAsync()
    {
        using AdoptionFixture fixture = new();
        string baseImage = fixture.CreateImage("images/approved.raw", "raw");
        fixture.Guest.AttachDisk("vda", baseImage, "raw");
        string regularFile = fixture.CreateImage("external/link-source.raw", "raw");
        string symbolicLink = Path.Combine(Path.GetDirectoryName(regularFile) ?? throw new InvalidOperationException("Missing fixture directory."), "symbolic.raw");
        bool hasSymbolicLink = TryCreateSymbolicLink(symbolicLink, regularFile);
        if (hasSymbolicLink)
        {
            fixture.Guest.AttachDisk("vdb", symbolicLink, "raw");
        }

        string hardLink = Path.Combine(Path.GetDirectoryName(regularFile) ?? throw new InvalidOperationException("Missing fixture directory."), "hard.raw");
        bool hasHardLink = TryCreateHardLink(hardLink, regularFile);
        if (hasHardLink)
        {
            fixture.Guest.AttachDisk("vdc", regularFile, "raw");
        }

        if (OperatingSystem.IsLinux())
        {
            fixture.Guest.AttachDisk("vdd", "/etc/kvm-fulladoption-test-placeholder.raw", "raw");
        }

        VirtualMachineAdoptionPreview preview = await fixture.CreateAdoptionService().GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.Candidate.Eligible && !preview.FullEligible, "Links and protected paths must leave configuration-only adoption as the available mode.");
        Assert(!GetStorage(preview, "vda").Managed, "Configured base-image files must never be owned.");
        if (hasSymbolicLink)
        {
            Assert(!GetStorage(preview, "vdb").Managed, "A symbolic link is not independently ownable.");
        }

        if (hasHardLink)
        {
            Assert(!GetStorage(preview, "vdc").Managed, "A regular file with multiple hard links is not independently ownable.");
        }

        if (OperatingSystem.IsLinux())
        {
            VirtualMachineAdoptionStorageResource protectedStorage = GetStorage(preview, "vdd");
            Assert(!protectedStorage.Managed && protectedStorage.Reason.Contains("System paths", StringComparison.Ordinal), "Protected paths should be rejected by policy before identity or image inspection.");
        }
    }

    private static async Task VerifyVolumeReferencesAsync()
    {
        using AdoptionFixture fixture = new();
        string target = fixture.CreateFile("external/volume.raw");
        string owned = fixture.CreateImage("external/eligible.qcow2", "qcow2");
        FakeDomain other = new("pool-user", _otherUuid);
        other.AttachPoolVolume("vda", "fixture-pool", "shared-volume");
        fixture.Host.PoolVolumes["fixture-pool/shared-volume"] = owned;
        fixture.Host.Domains.Add(other.Name, other);
        fixture.Guest.AttachDisk("vda", owned, "qcow2");

        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview shared = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(shared.Candidate.Eligible && !shared.FullEligible && !GetStorage(shared, "vda").Managed, "An external pool's direct reference must retain the candidate image.");
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, shared), "full adoption of a pool-referenced file");
        Assert(fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 0, "Pool references must block adoption before manifest preparation or metadata writes.");

        fixture.Host.PoolVolumes["fixture-pool/shared-volume"] = target;
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.FullEligible && GetStorage(preview, "vda").Managed, "An unrelated resolved pool volume should not poison an independent eligible image.");
        fixture.Host.PoolVolumes.Remove("fixture-pool/shared-volume");
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview), "confirmation after a pool volume becomes unresolvable");
        Assert(fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 0, "An unresolvable pool reference must fail closed without mutation.");

        fixture.Host.PoolVolumes["fixture-pool/shared-volume"] = target;
        await AdoptFullAsync(adoption, preview);
        fixture.Host.PoolVolumes["fixture-pool/shared-volume"] = owned;
        await VerifyStorageMutationRejectedAsync(fixture, "a pool volume reference to adopted storage");
        Assert(File.Exists(owned) && File.Exists(target), "A resolved pool-volume alias must preserve both files.");
    }

    private static async Task VerifySnapshotReferencesAsync()
    {
        using AdoptionFixture fixture = new();
        string disk = fixture.CreateImage("external/snapshot-owned.qcow2", "qcow2");
        fixture.Guest.AttachDisk("vda", disk, "qcow2");
        fixture.Guest.AddSnapshot("before-change");

        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.Candidate.Eligible && !preview.FullEligible && preview.FullReason.Contains("snapshots", StringComparison.OrdinalIgnoreCase), "A historical libvirt snapshot must disable full adoption while leaving configuration-only adoption available.");
        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview), "full adoption with historical libvirt snapshots");
        Assert(fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Count == 0 && File.Exists(disk), "Snapshot rejection must happen before manifest preparation or host mutation.");
        Assert(await fixture.Host.CreateClient().HasExternalDomainReferenceAsync(disk, _uuid, CancellationToken.None), "An excluded domain's historical snapshot remains a reference to its former disk path.");
        VirshVirtualMachine configured = await adoption.AdoptAsync(_name, _uuid, preview.ConfigurationFingerprint, CancellationToken.None);
        Assert(configured.ConfigOnly && fixture.Store.PrepareCalls == 0 && fixture.Host.Mutations.Single()[0] == "metadata", "The same guest can still be adopted through the configuration-only path without claiming storage.");

        fixture.Guest.SnapshotXmls.Clear();
        await AdoptFullAsync(adoption, await adoption.GetPreviewAsync(_name, CancellationToken.None));
        FakeDomain other = new("snapshot-user", _otherUuid);
        other.AddSnapshot("external-disk", new XElement("disks", new XElement("disk", new XAttribute("name", "vda"), new XAttribute("snapshot", "external"), new XElement("source", new XAttribute("file", disk)))));
        fixture.Host.Domains.Add(other.Name, other);
        await VerifyStorageMutationRejectedAsync(fixture, "another domain's external snapshot disk reference");
        other.SnapshotXmls.Clear();

        fixture.Guest.AddSnapshot("adopted-domain-snapshot");
        await VerifyStorageMutationRejectedAsync(fixture, "a snapshot created on the full-adopted domain");
        Assert(File.Exists(disk), "Snapshot safety must preserve the adopted disk.");
    }

    private static async Task VerifyNoncanonicalRetainedPathsAsync()
    {
        using AdoptionFixture fixture = new();
        string disk = fixture.CreateImage("external/independent.raw", "raw");
        string retained = fixture.CreateFile("external/retained.raw");
        string directory = Path.GetDirectoryName(disk) ?? throw new InvalidOperationException("Missing fixture directory.");
        string alias = Path.Combine(directory, ".", Path.GetFileName(retained));
        fixture.Guest.AttachDisk("vda", disk, "raw");
        fixture.Guest.AttachDisk("vdb", alias, "raw");
        fixture.Guest.Start();

        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        Assert(preview.FullEligible && GetStorage(preview, "vda").Managed && !GetStorage(preview, "vdb").Managed, "An unchanged noncanonical alias must be retained without poisoning independent storage in a running guest.");
        await AdoptFullAsync(adoption, preview);
        Assert(fixture.Store.Manifest?.Resources.Single(resource => resource.Target == "vdb") is { Managed: false } resource && resource.Path == alias, "The manifest must keep the retained attachment's raw path, not its canonical spelling.");

        XElement liveSource = fixture.Guest.GetLiveXml().Element("devices")!.Elements("disk").Last().Element("source")!;
        liveSource.SetAttributeValue("file", retained);
        await VerifyStorageMutationRejectedAsync(fixture, "a change in the raw spelling of a retained live path");
        liveSource.SetAttributeValue("file", alias);
        await fixture.CreateProvisioner().DeleteAsync(_name, force: true, deleteStorage: true, CancellationToken.None);
        Assert(!File.Exists(disk) && File.Exists(retained), "Deletion must remove only the canonical owned file and preserve the retained alias target.");

        using AdoptionFixture duplicates = new();
        string duplicate = duplicates.CreateImage("external/duplicate.raw", "raw");
        duplicates.Guest.AttachDisk("vda", duplicate, "raw");
        duplicates.Guest.AttachDisk("vdb", Path.Combine(Path.GetDirectoryName(duplicate)!, ".", Path.GetFileName(duplicate)), "raw");
        VirtualMachineAdoptionPreview repeated = await duplicates.CreateAdoptionService().GetPreviewAsync(_name, CancellationToken.None);
        Assert(!repeated.FullEligible && !GetStorage(repeated, "vda").Managed && !GetStorage(repeated, "vdb").Managed, "Two raw spellings of the same file must not grant ownership.");
    }

    private static async Task VerifyMissingManifestAsync()
    {
        using AdoptionFixture fixture = new();
        string disk = fixture.CreateImage("external/orphan.raw", "raw");
        string nvram = fixture.CreateFile("external/orphan.fd");
        fixture.Guest.AttachDisk("vda", disk, "raw");
        fixture.Guest.AttachNvram(nvram);
        VirtualMachineAdoptionService adoption = fixture.CreateAdoptionService();
        VirtualMachineAdoptionPreview preview = await adoption.GetPreviewAsync(_name, CancellationToken.None);
        string marker = VirtualMachineOwnershipPolicy.CreateFullAdoptionMarker(_uuid, Guid.NewGuid().ToString(), preview.StorageFingerprint);
        XElement metadata = fixture.Guest.PersistentXml.Element("metadata") ?? throw new InvalidOperationException("Missing fixture metadata.");
        metadata.Add(XElement.Parse(marker));
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(fixture.Guest.PersistentXml.ToString()) == VirtualMachineOwnership.AdoptedFull, "The fixture must have a valid full marker but no manifest.");
        Assert(await fixture.Host.CreateClient().GetOwnershipAsync(_name, CancellationToken.None) == VirtualMachineOwnership.None, "A marker without a durable manifest must grant no ownership.");

        await ExpectRejectionAsync(() => AdoptFullAsync(adoption, preview), "full-marker retry without a manifest");
        await ExpectRejectionAsync(() => fixture.CreateConfigurationManager().ResizeSystemDiskAsync(_name, 10, CancellationToken.None), "resize with a full marker but no manifest");
        VirtualMachineProvisioner provisioner = fixture.CreateProvisioner();
        await ExpectRejectionAsync(() => provisioner.DeleteAsync(_name, force: true, deleteStorage: false, CancellationToken.None), "undefine with a full marker but no manifest");
        await ExpectRejectionAsync(() => provisioner.DeleteAsync(_name, force: true, deleteStorage: true, CancellationToken.None), "storage deletion with a full marker but no manifest");
        Assert(
            fixture.Host.Mutations.Count == 0 && fixture.Store.PrepareCalls == 0 && fixture.Host.Domains.ContainsKey(_name)
            && File.Exists(disk) && File.Exists(nvram),
            "A missing manifest must prevent XML-based recovery and destructive actions.");
    }

    private static async Task VerifyDatabaseStoreAsync(DatabaseFixture fixture)
    {
        FullAdoptionResource[] files = [new("sda", "/external/adopted.raw", "disk:file:rw", "raw", true, true, string.Empty, "fixture-id")];
        FullAdoptionManifest request = new(_uuid, Guid.NewGuid().ToString(), _name, FullAdoptionSafety.Fingerprint(files), files);
        FullAdoptionManifest stored;
        ClusterDatabaseClient first = new(fixture.ConnectionString);
        ClusterDatabaseClient second = new(fixture.ConnectionString);
        {
            FullAdoptionStore writer = new(first);
            FullAdoptionStore contender = new(second);
            await Task.WhenAll(writer.InitializeAsync(), contender.InitializeAsync());
            FullAdoptionManifest alternative = request with { AdoptionId = Guid.NewGuid().ToString() };
            FullAdoptionManifest[] prepared = await Task.WhenAll(writer.PrepareAsync(request, CancellationToken.None), contender.PrepareAsync(alternative, CancellationToken.None));
            stored = prepared[0];
            Assert(prepared.All(manifest => manifest.AdoptionId == stored.AdoptionId && manifest.Status == "prepared" && manifest.Resources.SequenceEqual(files)), "Concurrent preparation should return the same immutable row to both store instances.");
            FullAdoptionResource[] differentFiles = [files[0] with { Path = "/external/different.raw" }];
            FullAdoptionManifest conflicting = request with { StorageFingerprint = FullAdoptionSafety.Fingerprint(differentFiles), Resources = differentFiles };
            await ExpectRejectionAsync(() => contender.PrepareAsync(conflicting, CancellationToken.None), "replacement of a prepared immutable manifest");
            await ExpectRejectionAsync(() => contender.PrepareAsync(request with { Resources = differentFiles }, CancellationToken.None), "replacement resources carrying the original fingerprint");
            string losingId = stored.AdoptionId == request.AdoptionId ? alternative.AdoptionId : request.AdoptionId;
            await ExpectRejectionAsync(() => writer.SetStatusAsync(_uuid, losingId, "prepared", "active", CancellationToken.None), "activation with the losing adoption ID");
            await Task.WhenAll(
                writer.SetStatusAsync(_uuid, stored.AdoptionId, "prepared", "active", CancellationToken.None),
                contender.SetStatusAsync(_uuid, stored.AdoptionId, "prepared", "active", CancellationToken.None));
        }

        ClusterDatabaseClient reopened = new(fixture.ConnectionString);
        FullAdoptionStore restarted = new(reopened);
        await restarted.InitializeAsync();
        FullAdoptionManifest? active = await restarted.GetAsync(_uuid, CancellationToken.None);
        Assert(
            active is { Status: "active" } && active.AdoptionId == stored.AdoptionId && active.Name == _name
            && active.StorageFingerprint == request.StorageFingerprint && active.Resources.SequenceEqual(files),
            "A restarted store should recover the entire immutable active manifest.");
        await restarted.SetStatusAsync(_uuid, stored.AdoptionId, "active", "deleting", CancellationToken.None);
        await ExpectRejectionAsync(() => restarted.SetStatusAsync(_uuid, stored.AdoptionId, "prepared", "active", CancellationToken.None), "a stale lifecycle transition");
        await restarted.SetStatusAsync(_uuid, stored.AdoptionId, "deleting", "deleted", CancellationToken.None);
        Assert(
            await restarted.FindByNameAsync(_name, CancellationToken.None) is { Status: "deleted" } tombstone
            && tombstone.AdoptionId == stored.AdoptionId && tombstone.Resources.SequenceEqual(files),
            "Deletion should leave a durable, name-searchable tombstone with the original file list.");
        await ExpectRejectionAsync(() => restarted.PrepareAsync(request, CancellationToken.None), "preparation over a deleted manifest");
        Console.WriteLine($"PASS full adoption MySQL: concurrent preparation, immutable contents, restart and lifecycle transitions");
    }

    private static Task<VirshVirtualMachine> AdoptFullAsync(VirtualMachineAdoptionService service, VirtualMachineAdoptionPreview preview, string uuid = _uuid)
    {
        return service.AdoptAsync(_name, uuid, preview.ConfigurationFingerprint, CancellationToken.None, full: true, storageFingerprint: preview.StorageFingerprint);
    }

    private static VirtualMachineAdoptionStorageResource GetStorage(VirtualMachineAdoptionPreview preview, string target)
    {
        return preview.Storage?.SingleOrDefault(resource => resource.Target == target)
            ?? throw new InvalidOperationException($"Expected preview storage target '{target}'.");
    }

    private static string DifferentHash(string hash)
    {
        return (hash[0] == '0' ? "1" : "0") + hash[1..];
    }

    private static bool TryCreateSymbolicLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Console.WriteLine("SKIP full adoption symbolic-link case: the temporary filesystem or current permissions do not support symbolic links.");
            return false;
        }
    }

    private static bool TryCreateHardLink(string link, string target)
    {
        bool succeeded = OperatingSystem.IsWindows()
            ? CreateWindowsHardLink(link, target, IntPtr.Zero)
            : CreateLinuxHardLink(target, link) == 0;
        if (!succeeded)
        {
            Console.WriteLine("SKIP full adoption hard-link case: the temporary filesystem could not create a hard link.");
        }

        return succeeded;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateWindowsHardLink(string link, string target, IntPtr securityAttributes);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int CreateLinuxHardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string target, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

    private static async Task ExpectRejectionAsync(Func<Task> action, string scenario)
    {
        try
        {
            await action();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected rejection of {scenario}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class AdoptionFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("kvm-fulladopt-reg-");
        private readonly IOptions<ProvisioningOptions> _options;
        private readonly VirtualMachineLockManager _locks = new();
        private readonly string _manifestPath;

        public AdoptionFixture()
        {
            _options = Options.Create(new ProvisioningOptions
            {
                AllowExistingVirtualMachineAdoption = true,
                BaseImageDirectory = Path.Combine(_directory.FullName, "images"),
                VirtualMachineDirectory = Path.Combine(_directory.FullName, "provisioned"),
            });
            _manifestPath = Path.Combine(_directory.FullName, "manifest.json");
            Store = new FileAdoptionStore(_manifestPath);
            Host = new FakeVirshHost(_options, () => Store);
            Host.Domains.Add(_name, Guest);
        }

        public FileAdoptionStore Store { get; private set; }

        public FakeVirshHost Host { get; }

        public FakeDomain Guest { get; } = new(_name, _uuid);

        public void ReopenStore()
        {
            Store = new FileAdoptionStore(_manifestPath);
        }

        public string CreateFile(string relativePath)
        {
            string path = Path.GetFullPath(Path.Combine(_directory.FullName, relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing fixture directory."));
            File.WriteAllText(path, "disposable storage fixture");
            return path;
        }

        public string CreateImage(string relativePath, string format, params string[] backingChain)
        {
            string path = CreateFile(relativePath);
            Host.Images.Add(path, new FakeImage(format, [path, .. backingChain]));
            return path;
        }

        public VirtualMachineAdoptionService CreateAdoptionService(bool durable = true)
        {
            return new VirtualMachineAdoptionService(_options, Host.CreateClient(), _locks, durable ? Store : null);
        }

        public VirtualMachineProvisioner CreateProvisioner()
        {
            return new VirtualMachineProvisioner(_options, Host.CreateClient(), _locks, NullLogger<VirtualMachineProvisioner>.Instance, Store);
        }

        public VirtualMachineConfigurationManager CreateConfigurationManager()
        {
            return new VirtualMachineConfigurationManager(_options, Host.CreateClient(), _locks, NullLogger<VirtualMachineConfigurationManager>.Instance, Store);
        }

        public void Dispose()
        {
            _directory.Delete(recursive: true);
        }
    }

    private sealed class FileAdoptionStore(string path) : IFullAdoptionStore
    {
        public FullAdoptionManifest? Manifest => File.Exists(path) ? JsonSerializer.Deserialize<FullAdoptionManifest>(File.ReadAllText(path)) : null;

        public int PrepareCalls { get; private set; }

        public Task<FullAdoptionManifest?> GetAsync(string uuid, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FullAdoptionManifest? manifest = Manifest;
            return Task.FromResult(manifest?.Uuid == uuid ? manifest : null);
        }

        public Task<FullAdoptionManifest?> FindByNameAsync(string name, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FullAdoptionManifest? manifest = Manifest;
            return Task.FromResult(manifest?.Name == name ? manifest : null);
        }

        public Task<FullAdoptionManifest> PrepareAsync(FullAdoptionManifest manifest, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrepareCalls++;
            FullAdoptionManifest? stored = Manifest;
            if (stored is null)
            {
                stored = manifest with { Status = "prepared" };
                File.WriteAllText(path, JsonSerializer.Serialize(stored));
            }

            if (stored.Uuid != manifest.Uuid || stored.Name != manifest.Name || stored.StorageFingerprint != manifest.StorageFingerprint
                || stored.Status is not ("prepared" or "active") || !stored.Resources.SequenceEqual(manifest.Resources))
            {
                throw new InvalidOperationException("The prepared manifest is immutable.");
            }

            return Task.FromResult(stored);
        }

        public Task SetStatusAsync(string uuid, string adoptionId, string expectedStatus, string status, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Manifest is not { } manifest || manifest.Uuid != uuid || manifest.AdoptionId != adoptionId || (manifest.Status != expectedStatus && manifest.Status != status))
            {
                throw new InvalidOperationException("The adoption lifecycle state changed.");
            }

            File.WriteAllText(path, JsonSerializer.Serialize(manifest with { Status = status }));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDomain(string name, string uuid)
    {
        public string Name { get; } = name;

        public string Uuid { get; } = uuid;

        public bool Running { get; set; }

        public XElement PersistentXml { get; } = new("domain", new XAttribute("type", "kvm"), new XElement("name", name), new XElement("uuid", uuid), new XElement("memory", 8388608), new XElement("vcpu", 4), new XElement("metadata", new XElement(XName.Get("foreign", "urn:fixtures"), "keep")), new XElement("os"), new XElement("devices"));

        public XElement? LiveXml { get; private set; }

        public List<string> SnapshotXmls { get; } = new();

        public XElement GetLiveXml()
        {
            return LiveXml ?? throw new InvalidOperationException("The fixture domain is not running.");
        }

        public void AddSnapshot(string name, XElement? disks = null)
        {
            SnapshotXmls.Add(new XElement("domainsnapshot", new XElement("name", name), disks, new XElement(PersistentXml)).ToString(SaveOptions.DisableFormatting));
        }

        public void AttachDisk(string target, string path, string format, bool boot = false)
        {
            XElement devices = PersistentXml.Element("devices") ?? throw new InvalidOperationException("Missing fixture devices.");
            devices.Add(new XElement(
                "disk",
                new XAttribute("type", "file"),
                new XAttribute("device", "disk"),
                new XElement("driver", new XAttribute("type", format)),
                new XElement("source", new XAttribute("file", path)),
                new XElement("target", new XAttribute("dev", target)),
                boot ? new XElement("boot", new XAttribute("order", 1)) : null));
        }

        public void AttachPoolVolume(string target, string pool, string volume)
        {
            XElement devices = PersistentXml.Element("devices") ?? throw new InvalidOperationException("Missing fixture devices.");
            devices.Add(new XElement(
                "disk",
                new XAttribute("type", "volume"),
                new XAttribute("device", "disk"),
                new XElement("driver", new XAttribute("type", "raw")),
                new XElement("source", new XAttribute("pool", pool), new XAttribute("volume", volume)),
                new XElement("target", new XAttribute("dev", target))));
        }

        public void AttachNvram(string path, string? template = null)
        {
            XElement os = PersistentXml.Element("os") ?? throw new InvalidOperationException("Missing fixture os element.");
            os.Add(new XElement("nvram", template is null ? null : new XAttribute("template", template), path));
        }

        public void Start()
        {
            Running = true;
            LiveXml = new XElement(PersistentXml);
        }
    }

    private sealed class FakeImage(string format, string[] chain)
    {
        public string Format { get; } = format;

        public string[] Chain { get; } = chain;

        public ulong SizeBytes { get; set; } = 8 * _gib;

        public bool HasSnapshots { get; set; }
    }

    private sealed class FakeVirshHost(IOptions<ProvisioningOptions> provisioningOptions, Func<FileAdoptionStore> getStore)
    {
        public Dictionary<string, FakeDomain> Domains { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, FakeImage> Images { get; } = new(StringComparer.Ordinal);

        public List<string[]> Mutations { get; } = new();

        public Dictionary<string, string> PoolVolumes { get; } = new(StringComparer.Ordinal);

        public bool ApplyMetadata { get; set; } = true;

        public IVirshClient CreateClient()
        {
            return new VirshClient(Options.Create(new LibvirtOptions()), RunAsync, getStore(), provisioningOptions);
        }

        private Task<string> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(file switch
            {
                "virsh" when arguments[0] == "--connect" => RunVirsh(arguments.Skip(2).ToArray()),
                "qemu-img" => RunQemuImg(arguments.ToArray()),
                _ => throw new NotImplementedException($"Unexpected test command '{file}'."),
            });
        }

        private string RunVirsh(string[] command)
        {
            if (command[0] == "list")
            {
                return string.Join('\n', Domains.Keys);
            }

            if (command[0] == "vol-path")
            {
                string key = command[Array.IndexOf(command, "--pool") + 1] + "/" + command[Array.IndexOf(command, "--vol") + 1];
                return PoolVolumes.TryGetValue(key, out string? path) ? path : throw new VirshCommandException(1, "failed to get volume path");
            }

            if (command[0] == "snapshot-list")
            {
                string snapshotReference = command[1];
                FakeDomain snapshotDomain = Domains.Values.SingleOrDefault(domain => domain.Name == snapshotReference || domain.Uuid == snapshotReference)
                    ?? throw new VirshCommandException(1, "failed to get domain");
                return string.Join('\n', snapshotDomain.SnapshotXmls.Select(xml => XElement.Parse(xml).Element("name")?.Value));
            }

            if (command[0] == "snapshot-dumpxml")
            {
                string snapshotReference = command[1];
                FakeDomain snapshotDomain = Domains.Values.SingleOrDefault(domain => domain.Name == snapshotReference || domain.Uuid == snapshotReference)
                    ?? throw new VirshCommandException(1, "failed to get domain");
                string snapshotName = command[2];
                return snapshotDomain.SnapshotXmls.Single(xml => XElement.Parse(xml).Element("name")?.Value == snapshotName);
            }

            string reference = command[0] == "dumpxml" ? command[^1] : command[1];
            FakeDomain domain = Domains.Values.SingleOrDefault(domain => domain.Name == reference || domain.Uuid == reference)
                ?? throw new VirshCommandException(1, "failed to get domain");
            switch (command[0])
            {
                case "dominfo":
                    return $"Name: {domain.Name}\nUUID: {domain.Uuid}\nId: 3\nState: {(domain.Running ? "running" : "shut off")}\nCPU(s): 4\nMax memory: 8388608 KiB\nUsed memory: 8388608 KiB\nPersistent: yes";
                case "dumpxml":
                    return (!command.Contains("--inactive", StringComparer.Ordinal) && domain.Running ? domain.LiveXml! : domain.PersistentXml).ToString(SaveOptions.DisableFormatting);
                case "metadata":
                    Mutations.Add(command);
                    SetMetadata(domain, command);
                    return string.Empty;
                case "destroy":
                    Mutations.Add(command);
                    domain.Running = false;
                    return string.Empty;
                case "undefine":
                    Mutations.Add(command);
                    Domains.Remove(domain.Name);
                    return string.Empty;
                case "blockresize":
                    Mutations.Add(command);
                    string liveXml = domain.GetLiveXml().ToString();
                    string path = VirshDomainXmlParser.Parse(liveXml).Disks.Single(disk => disk.TargetDevice == command[2]).SourceFile!;
                    string size = command[3];
                    Images[path].SizeBytes = size.EndsWith('B')
                        ? ulong.Parse(size[..^1], CultureInfo.InvariantCulture)
                        : ulong.Parse(size, CultureInfo.InvariantCulture) * 1024;
                    return string.Empty;
                case "vncdisplay":
                    return ":27";
                case "qemu-monitor-command":
                    Mutations.Add(command);
                    return string.Empty;
                default:
                    throw new NotImplementedException($"Unexpected test virsh command '{command[0]}'.");
            }
        }

        private void SetMetadata(FakeDomain domain, string[] arguments)
        {
            Assert(
                arguments[1] == domain.Uuid && arguments.Contains("--config", StringComparer.Ordinal)
                && !arguments.Contains("--live", StringComparer.Ordinal),
                "Adoption must set only persistent metadata by UUID.");
            XElement marker = XElement.Parse(arguments[Array.IndexOf(arguments, "--set") + 1]);
            if (marker.Attribute("mode")?.Value == "full")
            {
                Assert(
                    getStore().Manifest is { Status: "prepared" } prepared && prepared.Uuid == domain.Uuid
                    && prepared.AdoptionId == marker.Attribute("adoption-id")?.Value
                    && prepared.StorageFingerprint == marker.Attribute("storage-fingerprint")?.Value,
                    "The durable prepared row must match the marker when virsh is called.");
            }

            if (ApplyMetadata)
            {
                XElement metadata = domain.PersistentXml.Element("metadata") ?? throw new InvalidOperationException("Missing fixture metadata.");
                metadata.Elements(marker.Name).Remove();
                metadata.Add(marker);
            }
        }

        private string RunQemuImg(string[] command)
        {
            if (command[0] == "resize")
            {
                Mutations.Add(command);
                Images[command[^2]].SizeBytes = ulong.Parse(command[^1], CultureInfo.InvariantCulture);
                return string.Empty;
            }

            if (command[0] != "info")
            {
                throw new NotImplementedException($"Unexpected test qemu-img command '{command[0]}'.");
            }

            string path = command[^1];
            if (!Images.TryGetValue(path, out FakeImage? image))
            {
                throw new NotImplementedException($"Unexpected image inspection for '{path}'.");
            }

            if (command.Contains("--backing-chain", StringComparer.Ordinal))
            {
                return JsonSerializer.Serialize(image.Chain.Select(file => new { filename = file, format = Images[file].Format }));
            }

            return JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["format"] = image.Format,
                ["virtual-size"] = image.SizeBytes,
                ["snapshots"] = image.HasSnapshots ? new[] { "snapshot" } : Array.Empty<string>(),
            });
        }
    }
}

extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Security;
using Microsoft.Extensions.Options;
using System.Text;

public static class StoragePhase3RegressionTests
{
    public static async Task RunAsync()
    {
        VerifyPermissions();
        await VerifyStoragePoolsAndLvmThinGracefulDegradationAsync();
        await VerifyIsoDirectoryBoundaryAndMediaMountAsync();
        await VerifyDataDiskLifecycleAndGuardsAsync();
        Console.WriteLine("PASS storage phase 3: permissions, directory/LVM-Thin pools, ISO boundary/sdc media, data disk attach/resize/detach guards");
    }

    private static void VerifyPermissions()
    {
        Assert(AdminPermissions.IsKnown(AdminPermissions.Storage.Read), "storage.read must be registered.");
        Assert(AdminPermissions.IsKnown(AdminPermissions.Storage.Manage), "storage.manage must be registered.");
        Assert(AdminPermissions.IsKnown(AdminPermissions.Storage.MountIso), "iso.mount must be registered.");
        Assert(AdminPermissions.ForRole("reader").Contains("storage.read", StringComparer.Ordinal), "Reader must hold storage.read.");
        Assert(!AdminPermissions.ForRole("reader").Contains("storage.manage", StringComparer.Ordinal), "Reader must not hold storage.manage.");
        Assert(!AdminPermissions.ForRole("reader").Contains("iso.mount", StringComparer.Ordinal), "Reader must not hold iso.mount.");
        Assert(AdminPermissions.ForRole("administrator").Contains("storage.manage", StringComparer.Ordinal), "Administrator must hold storage.manage.");
        Assert(AdminPermissions.ForRole("administrator").Contains("iso.mount", StringComparer.Ordinal), "Administrator must hold iso.mount.");
    }

    private static async Task VerifyStoragePoolsAndLvmThinGracefulDegradationAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-pool-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string lvsJson = """
                {
                  "report": [
                    {
                      "lv": [
                        { "vg_name": "vg0", "lv_name": "thinpool", "lv_attr": "twi-aotz--", "lv_size": "107374182400", "data_percent": "25.00" },
                        { "vg_name": "vg0", "lv_name": "root", "lv_attr": "-wi-ao----", "lv_size": "53687091200", "data_percent": "" }
                      ]
                    }
                  ]
                }
                """;
            StoragePoolService service = new(
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = tempRoot, BaseImageDirectory = tempRoot }),
                Options.Create(new BackupOptions { BackupDirectory = tempRoot }),
                Options.Create(new StorageOptions { IsoDirectory = tempRoot, EnableLvmThinDiscovery = true }),
                (_, _) => Task.FromResult(new ExternalCommandResult(0, lvsJson, string.Empty)));
            IReadOnlyList<StoragePoolInfo> pools = await service.ListPoolsAsync(CancellationToken.None);
            Assert(pools.Count(pool => pool.Kind == "directory") == 4, "All 4 managed directory pools must be returned.");
            StoragePoolInfo thin = pools.Single(pool => pool.Kind == "lvm-thin");
            Assert(thin.Name == "vg0/thinpool" && thin.TotalBytes == 107374182400UL && thin.AvailableBytes == 80530636800UL, "LVM-Thin JSON parsing mismatch.");

            // Non-zero exit from lvs must degrade gracefully without failing pool listing.
            StoragePoolService fallback = new(
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = tempRoot, BaseImageDirectory = tempRoot }),
                Options.Create(new BackupOptions { BackupDirectory = tempRoot }),
                Options.Create(new StorageOptions { IsoDirectory = tempRoot, EnableLvmThinDiscovery = true }),
                (_, _) => Task.FromResult(new ExternalCommandResult(127, string.Empty, "command not found")));
            IReadOnlyList<StoragePoolInfo> degraded = await fallback.ListPoolsAsync(CancellationToken.None);
            Assert(degraded.Count == 4 && degraded.All(pool => pool.Kind == "directory"), "Missing lvs must degrade cleanly to directory pools.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static async Task VerifyIsoDirectoryBoundaryAndMediaMountAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-iso-test-{Guid.NewGuid():N}");
        string isoRoot = Path.Combine(tempRoot, "isos");
        string vmRoot = Path.Combine(tempRoot, "vms");
        string uuid = Guid.NewGuid().ToString("D");
        string vmDir = Path.Combine(vmRoot, "web-01");
        Directory.CreateDirectory(isoRoot);
        Directory.CreateDirectory(vmDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(isoRoot, "ubuntu.iso"), Encoding.UTF8.GetBytes("iso-bytes"));
            await File.WriteAllBytesAsync(Path.Combine(isoRoot, "notes.txt"), Encoding.UTF8.GetBytes("not-an-iso"));
            await File.WriteAllTextAsync(Path.Combine(vmDir, ".managed-by-kvmcontrol"), uuid, Encoding.UTF8);

            FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.Full, VirshVirtualMachineState.Shutoff, MakeDomainXml("web-01", uuid));
            IsoMediaService service = new(
                Options.Create(new StorageOptions { IsoDirectory = isoRoot }),
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = vmRoot }),
                Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
                virsh,
                new VirtualMachineLockManager());

            IsoListResult list = await service.ListIsosAsync(CancellationToken.None);
            Assert(list.Images.Count == 1 && list.Images[0].FileName == "ubuntu.iso", "ISO scanner must return only valid .iso files.");

            await ExpectThrowsAsync<ArgumentException>(() => service.MountIsoAsync("web-01", uuid, "../ubuntu.iso", applyLive: false, CancellationToken.None));
            await ExpectThrowsAsync<ArgumentException>(() => service.MountIsoAsync("web-01", uuid, "notes.txt", applyLive: false, CancellationToken.None));

            VmMediaStateResult mounted = await service.MountIsoAsync("web-01", uuid, "ubuntu.iso", applyLive: false, CancellationToken.None);
            Assert(mounted.TargetDevice == "sdc" && mounted.MountedIsoFileName == "ubuntu.iso", "ISO must mount on dedicated sdc target.");
            Assert(virsh.DomainXml.Contains("dev=\"sdc\"", StringComparison.Ordinal), "Mounted ISO XML must persist sdc cdrom.");

            VmMediaStateResult ejected = await service.EjectIsoAsync("web-01", uuid, applyLive: false, CancellationToken.None);
            Assert(string.IsNullOrEmpty(ejected.MountedIsoFileName) && !virsh.DomainXml.Contains("dev=\"sdc\"", StringComparison.Ordinal), "Ejecting ISO must remove sdc cdrom.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static async Task VerifyDataDiskLifecycleAndGuardsAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-datadisk-test-{Guid.NewGuid():N}");
        string vmRoot = Path.Combine(tempRoot, "vms");
        string uuid = Guid.NewGuid().ToString("D");
        string vmDir = Path.Combine(vmRoot, "web-01");
        Directory.CreateDirectory(vmDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(vmDir, ".managed-by-kvmcontrol"), uuid, Encoding.UTF8);
            FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.ConfigurationOnly, VirshVirtualMachineState.Shutoff, MakeDomainXml("web-01", uuid));
            VmDataDiskService service = new(
                Options.Create(new StorageOptions { MaxDataDisksPerVm = 2, MaxDataDiskGiB = 100 }),
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = vmRoot }),
                virsh,
                new VirtualMachineLockManager(),
                (startInfo, _) =>
                {
                    string[] args = startInfo.ArgumentList.ToArray();
                    string dst = args[^2];
                    File.WriteAllBytes(dst, Encoding.UTF8.GetBytes("mock-data-qcow2"));
                    return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
                });

            await ExpectThrowsAsync<InvalidOperationException>(() => service.CreateAndAttachAsync("web-01", uuid, "d1", 10, CancellationToken.None));

            virsh.Ownership = VirtualMachineOwnership.Full;
            VmDataDiskMutationResult first = await service.CreateAndAttachAsync("web-01", uuid, "d1", 10, CancellationToken.None);
            Assert(first.Disk.TargetDevice == "vdb" && first.Disk.FileName == "data-d1.qcow2", "First data disk must allocate vdb.");

            VmDataDiskMutationResult second = await service.CreateAndAttachAsync("web-01", uuid, "d2", 20, CancellationToken.None);
            Assert(second.Disk.TargetDevice == "vdc", "Second data disk must allocate vdc.");

            await ExpectThrowsAsync<InvalidOperationException>(() => service.CreateAndAttachAsync("web-01", uuid, "d3", 5, CancellationToken.None));
            await ExpectThrowsAsync<ArgumentException>(() => service.ResizeAsync("web-01", uuid, "vda", 100, CancellationToken.None));
            await ExpectThrowsAsync<InvalidOperationException>(() => service.ResizeAsync("web-01", uuid, "vdb", 5, CancellationToken.None));

            VmDataDiskMutationResult resized = await service.ResizeAsync("web-01", uuid, "vdb", 30, CancellationToken.None);
            Assert(resized.Disk.VirtualSizeBytes == 30UL * 1024UL * 1024UL * 1024UL, "Growth resize must succeed.");

            string diskFile = Path.Combine(vmDir, "data-d1.qcow2");
            await service.DetachAsync("web-01", uuid, "vdb", deleteFile: true, CancellationToken.None);
            Assert(!File.Exists(diskFile) && !virsh.DomainXml.Contains("dev=\"vdb\"", StringComparison.Ordinal), "Detach with deleteFile must remove exact file and XML entry.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static string MakeDomainXml(string name, string uuid)
    {
        return $"<domain type='kvm'><name>{name}</name><uuid>{uuid}</uuid><memory unit='KiB'>1048576</memory><currentMemory unit='KiB'>1048576</currentMemory><vcpu>2</vcpu><devices><disk type='file' device='disk'><driver name='qemu' type='qcow2'/><source file='/var/lib/kvmcontrol/virtual-machines/{name}/disk.qcow2'/><target dev='vda' bus='virtio'/></disk></devices></domain>";
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task ExpectThrowsAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private sealed class FakeVirshClient(string uuid, VirtualMachineOwnership ownership, VirshVirtualMachineState state, string domainXml) : IVirshClient
    {
        private readonly Dictionary<string, ulong> _sizes = new(StringComparer.Ordinal);

        public VirtualMachineOwnership Ownership { get; set; } = ownership;

        public VirshVirtualMachineState State { get; set; } = state;

        public string DomainXml { get; set; } = domainXml;

        public Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult<VirshVirtualMachine?>(new VirshVirtualMachine("web-01", uuid, 1, State, 1024, 2, true));
        }

        public Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Ownership);
        }

        public Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken)
        {
            return Task.FromResult(new VirshDomainXml(DomainXml, VirshDomainXmlParser.Parse(DomainXml)));
        }

        public Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken)
        {
            DomainXml = File.ReadAllText(domainXmlPath, Encoding.UTF8);
            return Task.CompletedTask;
        }

        public Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken)
        {
            return Task.FromResult(_sizes.TryGetValue(diskPath, out ulong size) ? size : 10UL * 1024UL * 1024UL * 1024UL);
        }

        public Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken)
        {
            _sizes[diskPath] = sizeBytes;
            return Task.CompletedTask;
        }

        public Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> GetDomainStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UndefineAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

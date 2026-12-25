extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Security;
using Microsoft.Extensions.Options;
using System.Text;

public static class AdvancedPhases456RegressionTests
{
    public static async Task RunAsync()
    {
        VerifyPermissions();
        await VerifyFirewallRulesAndNftIsolationAsync();
        await VerifyMigrationPreflightAndPassthroughBlockAsync();
        await VerifyPassthroughExclusiveOwnershipAsync();
        Console.WriteLine("PASS phases 4/5/6: permissions, isolated nftables firewall, migration preflight + passthrough live block, PCI/USB exclusive passthrough (no vGPU)");
    }

    private static void VerifyPermissions()
    {
        string[] expected =
        [
            AdminPermissions.Security.FirewallManage,
            AdminPermissions.Security.FloatingIpManage,
            AdminPermissions.Security.BandwidthManage,
            AdminPermissions.HighAvailability.Migrate,
            AdminPermissions.HighAvailability.Manage,
            AdminPermissions.Passthrough.Read,
            AdminPermissions.Passthrough.Manage,
        ];
        foreach (string permission in expected)
        {
            Assert(AdminPermissions.IsKnown(permission), $"Permission '{permission}' must be registered.");
            Assert(AdminPermissions.ForRole("administrator").Contains(permission, StringComparer.Ordinal), $"Administrator must hold '{permission}'.");
        }

        Assert(AdminPermissions.ForRole("reader").Contains("passthrough.read", StringComparer.Ordinal), "Reader must hold passthrough.read.");
        Assert(!AdminPermissions.ForRole("reader").Contains("passthrough.manage", StringComparer.Ordinal), "Reader must not hold passthrough.manage.");
        Assert(!AdminPermissions.ForRole("reader").Contains("vm.migrate", StringComparer.Ordinal), "Reader must not hold vm.migrate.");
        Assert(!AdminPermissions.ForRole("reader").Contains("firewall.manage", StringComparer.Ordinal), "Reader must not hold firewall.manage.");
    }

    private static async Task VerifyFirewallRulesAndNftIsolationAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-fw-test-{Guid.NewGuid():N}");
        string uuid = Guid.NewGuid().ToString("D");
        try
        {
            FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.Full, VirshVirtualMachineState.Running, MakeDomainXml("web-01", uuid));
            List<string> scripts = [];
            VmFirewallService service = new(
                Options.Create(new FirewallOptions { Enabled = true, StateDirectory = tempRoot, TableName = "kvmcontrol_fw" }),
                virsh,
                new VirtualMachineLockManager(),
                (startInfo, _) =>
                {
                    string file = startInfo.ArgumentList[^1];
                    scripts.Add(File.ReadAllText(file, Encoding.UTF8));
                    return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
                });

            await ExpectThrowsAsync<ArgumentException>(() => service.ApplyRulesAsync(
                "web-01",
                uuid,
                [new VmFirewallRuleSpec("r1", "in", "tcp", "99999", string.Empty, "accept", 100, true)],
                CancellationToken.None));

            VmFirewallApplyResult applied = await service.ApplyRulesAsync(
                "web-01",
                uuid,
                [
                    new VmFirewallRuleSpec("r2", "in", "tcp", "80-81", "10.0.0.0/8", "accept", 200, true),
                    new VmFirewallRuleSpec("r1", "in", "any", string.Empty, "2001:db8::/32", "drop", 100, true),
                    new VmFirewallRuleSpec("r3", "out", "udp", "53", string.Empty, "accept", 300, false),
                ],
                CancellationToken.None);

            Assert(applied.NftApplied && applied.AppliedCount == 2 && scripts.Count == 1, "Enabled firewall rules must apply via isolated nft table.");
            Assert(scripts[0].Contains("add table inet kvmcontrol_fw", StringComparison.Ordinal) && scripts[0].Contains("ip6 saddr 2001:db8::/32 drop", StringComparison.Ordinal) && scripts[0].Contains("ip saddr 10.0.0.0/8 tcp dport 80-81 accept", StringComparison.Ordinal), "Generated nft script must isolate table and support IPv4/IPv6 + port ranges.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static async Task VerifyMigrationPreflightAndPassthroughBlockAsync()
    {
        string uuid = Guid.NewGuid().ToString("D");
        string xmlWithPci = $"<domain type='kvm'><name>web-01</name><uuid>{uuid}</uuid><memory unit='KiB'>1048576</memory><currentMemory unit='KiB'>1048576</currentMemory><vcpu>2</vcpu><devices><hostdev mode='subsystem' type='pci' managed='yes'><source><address domain='0x0000' bus='0x03' slot='0x00' function='0x0'/></source></hostdev></devices></domain>";
        FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.Full, VirshVirtualMachineState.Running, xmlWithPci);
        VmMigrationService service = new(
            Options.Create(new MigrationOptions { Enabled = true }),
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            virsh,
            new VirtualMachineLockManager(),
            (_, _) => Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty)));

        MigrationPreflightResult blocked = await service.PreflightAsync("web-01", uuid, "qemu+ssh://node-b/system", live: true, CancellationToken.None);
        Assert(!blocked.Allowed && blocked.PassthroughDeviceCount == 1, "Live migration must be blocked when passthrough hostdevs are attached.");
        await ExpectThrowsAsync<InvalidOperationException>(() => service.MigrateAsync("web-01", uuid, "qemu+ssh://node-b/system", live: true, copyStorageAll: false, CancellationToken.None));

        MigrationPreflightResult badUri = await service.PreflightAsync("web-01", uuid, "qemu+ssh://evil;rm -rf /", live: false, CancellationToken.None);
        Assert(!badUri.Allowed, "Malformed target URI must be rejected.");

        virsh.DomainXml = MakeDomainXml("web-01", uuid);
        MigrationPreflightResult allowed = await service.PreflightAsync("web-01", uuid, "qemu+ssh://node-b/system", live: true, CancellationToken.None);
        Assert(allowed.Allowed && allowed.PassthroughDeviceCount == 0, "Clean running full VM must pass migration preflight.");
    }

    private static async Task VerifyPassthroughExclusiveOwnershipAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-pt-test-{Guid.NewGuid():N}");
        string vmDir = Path.Combine(tempRoot, "web-01");
        Directory.CreateDirectory(vmDir);
        string uuid = Guid.NewGuid().ToString("D");
        try
        {
            FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.Full, VirshVirtualMachineState.Shutoff, MakeDomainXml("web-01", uuid));
            virsh.OtherDomainXml = $"<domain type='kvm'><name>other-vm</name><uuid>{Guid.NewGuid():D}</uuid><memory unit='KiB'>1048576</memory><currentMemory unit='KiB'>1048576</currentMemory><vcpu>2</vcpu><devices><hostdev mode='subsystem' type='pci' managed='yes'><source><address domain='0x0000' bus='0x05' slot='0x00' function='0x0'/></source></hostdev></devices></domain>";
            HostPassthroughService service = new(
                Options.Create(new PassthroughOptions { Enabled = true }),
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = tempRoot }),
                virsh,
                new VirtualMachineLockManager());

            // Device owned by another VM must be refused.
            await ExpectThrowsAsync<InvalidOperationException>(() => service.AttachPciAsync("web-01", uuid, "0000:05:00.0", CancellationToken.None));

            // Free device attaches and detaches cleanly.
            VmPassthroughState attached = await service.AttachPciAsync("web-01", uuid, "0000:03:00.0", CancellationToken.None);
            Assert(attached.PciAddresses.SequenceEqual(["0000:03:00.0"]), "PCI hostdev must persist after attach.");

            VmPassthroughState detached = await service.DetachPciAsync("web-01", uuid, "0000:03:00.0", CancellationToken.None);
            Assert(detached.PciAddresses.Count == 0, "PCI hostdev must be removed after detach.");

            // Running VM must block passthrough modification.
            virsh.State = VirshVirtualMachineState.Running;
            await ExpectThrowsAsync<InvalidOperationException>(() => service.AttachUsbAsync("web-01", uuid, "046d", "c52b", CancellationToken.None));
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
        return $"<domain type='kvm'><name>{name}</name><uuid>{uuid}</uuid><memory unit='KiB'>1048576</memory><currentMemory unit='KiB'>1048576</currentMemory><vcpu>2</vcpu><devices></devices></domain>";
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
        public VirtualMachineOwnership Ownership { get; set; } = ownership;

        public VirshVirtualMachineState State { get; set; } = state;

        public string DomainXml { get; set; } = domainXml;

        public string? OtherDomainXml { get; set; }

        public Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult<VirshVirtualMachine?>(new VirshVirtualMachine("web-01", uuid, 1, State, 1024, 2, true));
        }

        public Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Ownership);
        }

        public Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<string>>(OtherDomainXml is null ? ["web-01"] : ["web-01", "other-vm"]);
        }

        public Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken)
        {
            if (name == "other-vm" && OtherDomainXml is not null)
            {
                return Task.FromResult(new VirshDomainXml(OtherDomainXml, VirshDomainXmlParser.Parse(OtherDomainXml)));
            }

            return Task.FromResult(new VirshDomainXml(DomainXml, VirshDomainXmlParser.Parse(DomainXml)));
        }

        public Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken)
        {
            DomainXml = File.ReadAllText(domainXmlPath, Encoding.UTF8);
            return Task.CompletedTask;
        }

        public Task<bool> HasDomainSnapshotsAsync(string uuid, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> GetDomainStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UndefineAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

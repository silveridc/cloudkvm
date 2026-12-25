extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Model.Options;
using Control.Services;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Text;

public static class VmLifecyclePhase1ARegressionTests
{
    public static async Task RunAsync()
    {
        TestOptionsAndAuditDefaults();
        await TestExtendedPowerActionsAsync();
        TestRescueModeXmlRoundTrip();
        await TestGuestCredentialsServiceAsync();
        await TestRecycleBinWorkflowAndDeleteProtectionAsync();
        Console.WriteLine("PASS Phase 1A lifecycle: power actions, rescue XML, credentials redaction, recycle bin & defaults");
    }

    private static void TestOptionsAndAuditDefaults()
    {
        RecycleBinOptions defaults = new();
        Assert(defaults.DefaultRetentionDays == 7, "Recycle bin default retention must be 7 days.");
        Assert(!defaults.AutoPurgeEnabled, "Recycle bin auto-purge must be disabled by default.");
        Assert(Control.Security.AdminPermissions.IsKnown("vm.credentials"), "vm.credentials must be registered.");
        Assert(Control.Security.AdminPermissions.IsKnown("vm.rescue"), "vm.rescue must be registered.");
        Assert(Control.Security.AdminPermissions.IsKnown("vm.reinstall"), "vm.reinstall must be registered.");
    }

    private static async Task TestExtendedPowerActionsAsync()
    {
        string uuid = "11111111-2222-3333-4444-555555555555";
        string managedXml = $"""
            <domain type='kvm'>
              <name>vm-power</name>
              <uuid>{uuid}</uuid>
              <memory unit='KiB'>1048576</memory>
              <currentMemory unit='KiB'>1048576</currentMemory>
              <vcpu>2</vcpu>
              <metadata>
                <kvmcontrol:managed xmlns:kvmcontrol='urn:kvmcontrol:managed' version='1'>{uuid}</kvmcontrol:managed>
              </metadata>
            </domain>
            """;
        List<string> recordedCommands = [];
        VirshClient client = new(
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (_, args, _) =>
            {
                string joined = string.Join(' ', args);
                if (args.Contains("dominfo"))
                {
                    return Task.FromResult($"Id: 1\nName: vm-power\nUUID: {uuid}\nState: running\nMax memory: 1048576 KiB\nUsed memory: 1048576 KiB\nCPU(s): 2\nPersistent: yes");
                }

                if (args.Contains("dumpxml"))
                {
                    return Task.FromResult(managedXml);
                }

                recordedCommands.Add(joined);
                return Task.FromResult(string.Empty);
            });

        await client.ChangePowerStateAsync("vm-power", VirshPowerAction.Reset, CancellationToken.None);
        await client.ChangePowerStateAsync("vm-power", VirshPowerAction.Pause, CancellationToken.None);
        await client.ChangePowerStateAsync("vm-power", VirshPowerAction.Resume, CancellationToken.None);

        Assert(recordedCommands.Any(cmd => cmd.Contains($"reset {uuid}")), "Reset must map to virsh reset.");
        Assert(recordedCommands.Any(cmd => cmd.Contains($"suspend {uuid}")), "Pause must map to virsh suspend.");
        Assert(recordedCommands.Any(cmd => cmd.Contains($"resume {uuid}")), "Resume must map to virsh resume.");
    }

    private static void TestRescueModeXmlRoundTrip()
    {
        const string uuid = "22222222-3333-4444-5555-666666666666";
        const string iso = "/var/lib/kvmcontrol/images/rescue.iso";
        const string osBootDomain = $"""
            <domain type='kvm'>
              <name>vm-rescue</name>
              <uuid>{uuid}</uuid>
              <os>
                <type arch='x86_64' machine='q35'>hvm</type>
                <boot dev='hd'/>
              </os>
              <devices>
                <disk type='file' device='disk'>
                  <source file='/tmp/disk.qcow2'/>
                  <target dev='vda' bus='virtio'/>
                </disk>
                <disk type='file' device='cdrom'>
                  <source file='/tmp/cloud-init.iso'/>
                  <target dev='sda' bus='sata'/>
                  <readonly/>
                </disk>
              </devices>
            </domain>
            """;

        string entered = RescueModeXml.Enter(osBootDomain, "vm-rescue", uuid, iso);
        RescueModeState active = RescueModeXml.Read(entered, "vm-rescue", uuid);
        Assert(active.Enabled && active.IsoPath == iso && active.TargetDevice == "sdb", "Rescue mode must attach ISO on sdb without colliding with cloud-init sda.");
        Assert(entered.Contains("dev=\"cdrom\""), "Rescue mode must boot cdrom first.");

        string idempotent = RescueModeXml.Enter(entered, "vm-rescue", uuid, iso);
        Assert(RescueModeXml.Read(idempotent, "vm-rescue", uuid).Enabled, "Entering rescue mode twice must stay idempotent.");

        string exited = RescueModeXml.Exit(entered, "vm-rescue", uuid);
        RescueModeState restored = RescueModeXml.Read(exited, "vm-rescue", uuid);
        Assert(!restored.Enabled, "Exit must clear rescue metadata.");
        Assert(!exited.Contains(iso), "Exit must remove rescue ISO cdrom.");
        Assert(exited.Contains("dev=\"hd\"") && !exited.Contains("dev=\"cdrom\""), "Exit must restore original os boot order.");
    }

    private static async Task TestGuestCredentialsServiceAsync()
    {
        const string uuid = "33333333-4444-5555-6666-777777777777";
        const string secretPassword = "SuperSecret-Test-Password-99!";
        string xml = $"""
            <domain type='kvm'>
              <name>vm-cred</name>
              <uuid>{uuid}</uuid>
              <memory unit='KiB'>1048576</memory>
              <currentMemory unit='KiB'>1048576</currentMemory>
              <vcpu>2</vcpu>
              <devices>
                <channel type='unix'>
                  <target type='virtio' name='org.qemu.guest_agent.0' state='connected'/>
                </channel>
              </devices>
            </domain>
            """;

        List<string> sentPayloads = [];
        FakeVirshClient virsh = new(
            new VirshVirtualMachine("vm-cred", uuid, 1, VirshVirtualMachineState.Running, 1024, 2, true),
            xml);
        GuestCredentialsService service = new(
            virsh,
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (start, _) =>
            {
                string payload = start.ArgumentList[^1];
                sentPayloads.Add(payload);
                if (payload.Contains("guest-file-open"))
                {
                    return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes("{\"return\":42}"));
                }

                return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes("{\"return\":{}}"));
            });

        GuestCredentialsResetResult result = await service.ResetAsync(
            "vm-cred",
            uuid,
            "cloud",
            secretPassword,
            ["ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAITestKey user@host"],
            CancellationToken.None);

        Assert(result.GuestAgent == "online" && result.PasswordApplied && result.SshKeysApplied, "Credentials reset must succeed when agent is connected.");
        Assert(sentPayloads.All(payload => !payload.Contains(secretPassword)), "Plaintext password must never appear in guest-agent JSON.");
        string expectedBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secretPassword));
        Assert(sentPayloads.Any(payload => payload.Contains("guest-set-user-password") && payload.Contains(expectedBase64)), "Password must be sent base64-encoded to guest-set-user-password.");

        // Validation must reject short or multiline passwords.
        bool rejected = false;
        try
        {
            await service.ResetAsync("vm-cred", uuid, "cloud", "short", [], CancellationToken.None);
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        Assert(rejected, "Short passwords must be rejected.");
    }

    private static async Task TestRecycleBinWorkflowAndDeleteProtectionAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-recycle-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string vmName = "vm-recycle";
            string uuid = "44444444-5555-6666-7777-888888888888";
            string deleteId = "abcdef0123456789abcdef0123456789";
            string vmDir = Path.Combine(tempRoot, vmName);
            Directory.CreateDirectory(vmDir);
            await File.WriteAllTextAsync(Path.Combine(vmDir, ".managed-by-kvmcontrol"), uuid);
            await File.WriteAllTextAsync(Path.Combine(vmDir, "disk.qcow2"), "fake-disk-data");

            string protectedXml = $"""
                <domain type='kvm'>
                  <name>{vmName}</name>
                  <uuid>{uuid}</uuid>
                  <memory unit='KiB'>1048576</memory>
                  <currentMemory unit='KiB'>1048576</currentMemory>
                  <vcpu>2</vcpu>
                  <metadata>
                    <kvmcontrol:managed xmlns:kvmcontrol='urn:kvmcontrol:managed' version='1'>{uuid}</kvmcontrol:managed>
                    <ops:vm-operations xmlns:ops='urn:kvmcontrol:vm-operations' version='1' delete-protection='true' auto-start='false' startup-order='100' startup-delay-seconds='0' shutdown-timeout-seconds='60'/>
                  </metadata>
                </domain>
                """;
            string normalXml = $"""
                <domain type='kvm'>
                  <name>{vmName}</name>
                  <uuid>{uuid}</uuid>
                  <memory unit='KiB'>1048576</memory>
                  <currentMemory unit='KiB'>1048576</currentMemory>
                  <vcpu>2</vcpu>
                  <metadata>
                    <kvmcontrol:managed xmlns:kvmcontrol='urn:kvmcontrol:managed' version='1'>{uuid}</kvmcontrol:managed>
                  </metadata>
                </domain>
                """;

            FakeVirshClient virsh = new(
                new VirshVirtualMachine(vmName, uuid, -1, VirshVirtualMachineState.Shutoff, 1024, 2, true),
                protectedXml);
            VirtualMachineLifecycleService service = new(
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = tempRoot }),
                virsh,
                new VirtualMachineLockManager());

            bool blocked = false;
            try
            {
                await service.MoveToRecycleBinAsync(vmName, uuid, deleteId, force: false, CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                blocked = true;
            }

            Assert(blocked, "Delete protection must block moving VM to recycle bin.");

            virsh.SetXml(normalXml);
            RecycleVmResult recycled = await service.MoveToRecycleBinAsync(vmName, uuid, deleteId, force: false, CancellationToken.None);
            Assert(recycled.OwnershipKind == "managed" && recycled.ManifestSha256.Length == 64, "Recycle result must record ownership and manifest SHA-256.");
            Assert(!Directory.Exists(vmDir), "Original VM directory must be freed after recycling.");
            Assert(virsh.Current is null, "Domain must be undefined after recycling.");

            VirshVirtualMachine restored = await service.RestoreFromRecycleBinAsync(vmName, uuid, deleteId, start: false, CancellationToken.None);
            Assert(restored.Uuid == uuid && Directory.Exists(vmDir), "Restore must bring back the original VM directory and domain.");

            string deleteId2 = "fedcba9876543210fedcba9876543210";
            await service.MoveToRecycleBinAsync(vmName, uuid, deleteId2, force: false, CancellationToken.None);
            PurgeRecycledVmResult purged = await service.PurgeRecycledAsync(vmName, uuid, deleteId2, null, deleteStorage: true, CancellationToken.None);
            Assert(purged.StorageRemoved && purged.CanRelease, "Purge must remove payload storage and authorize IP release.");
            Assert(!Directory.Exists(Path.Combine(tempRoot, ".recycle-bin", deleteId2)), "Purge must remove recycle bin entry directory.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FakeVirshClient(VirshVirtualMachine? initial, string xml) : IVirshClient
    {
        private string _xml = xml;

        public VirshVirtualMachine? Current { get; private set; } = initial;

        public void SetXml(string value)
        {
            _xml = value;
        }

        public Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<VirshVirtualMachine>>(Current is null ? [] : [Current]);

        public Task<string> GetDomainStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Current is not null && (Current.Name == name || string.Equals(Current.Uuid, name, StringComparison.OrdinalIgnoreCase)) ? Current : null);

        public Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Current is not null && (Current.Name == name || string.Equals(Current.Uuid, name, StringComparison.OrdinalIgnoreCase)));

        public Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken) =>
            Task.FromResult(Current!);

        public Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken)
        {
            _xml = File.ReadAllText(domainXmlPath);
            System.Xml.Linq.XElement root = System.Xml.Linq.XDocument.Parse(_xml).Root!;
            Current = new VirshVirtualMachine(
                root.Element("name")!.Value,
                root.Element("uuid")!.Value,
                -1,
                VirshVirtualMachineState.Shutoff,
                1024,
                2,
                true);
            return Task.CompletedTask;
        }

        public Task UndefineAsync(string name, CancellationToken cancellationToken)
        {
            Current = null;
            return Task.CompletedTask;
        }

        public Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
        {
            Current = null;
            return Task.FromResult(true);
        }

        public Task<bool> UndefinePreservingNvramIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
        {
            if (Current is null || !string.Equals(Current.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(false);
            }

            Current = null;
            return Task.FromResult(true);
        }

        public Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Current is not null);

        public Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Current is null ? VirtualMachineOwnership.None : VirtualMachineOwnership.Full);

        public Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(Current is null ? [] : [Current.Name]);

        public Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken) =>
            GetVirtualMachineAsync(name, cancellationToken);

        public Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken) =>
            Task.FromResult(new VirshDomainXml(_xml, VirshDomainXmlParser.Parse(_xml)));

        public Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> HasDomainSnapshotsAsync(string uuid, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

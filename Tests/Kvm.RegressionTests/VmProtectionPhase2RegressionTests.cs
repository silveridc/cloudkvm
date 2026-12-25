extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Data.Entity;
using Control.Security;
using Control.Services;
using Microsoft.Extensions.Options;
using System.Text;

public static class VmProtectionPhase2RegressionTests
{
    public static async Task RunAsync()
    {
        VerifyPermissions();
        await VerifySnapshotParsingAndGuardsAsync();
        await VerifyBackupBoundaryManifestAndDeleteProtectionAsync();
        VerifyBackupRetentionPruning();
        Console.WriteLine("PASS vm protection phase 2: permissions, snapshot XML allowlist/guards, backup boundary/manifest/SHA/delete-protection, retention pruning");
    }

    private static void VerifyPermissions()
    {
        Assert(AdminPermissions.IsKnown(AdminPermissions.VirtualMachines.Snapshot), "vm.snapshot must be registered.");
        Assert(AdminPermissions.IsKnown(AdminPermissions.VirtualMachines.Backup), "vm.backup must be registered.");
        Assert(AdminPermissions.ForRole("administrator").Contains("vm.snapshot", StringComparer.Ordinal), "Administrator must hold vm.snapshot.");
        Assert(AdminPermissions.ForRole("administrator").Contains("vm.backup", StringComparer.Ordinal), "Administrator must hold vm.backup.");
        Assert(!AdminPermissions.ForRole("reader").Contains("vm.snapshot", StringComparer.Ordinal), "Reader must not hold vm.snapshot.");
        Assert(!AdminPermissions.ForRole("reader").Contains("vm.backup", StringComparer.Ordinal), "Reader must not hold vm.backup.");
    }

    private static async Task VerifySnapshotParsingAndGuardsAsync()
    {
        string uuid = Guid.NewGuid().ToString("D");
        string snapXml = """
            <domainsnapshot>
              <name>snap-01</name>
              <description>before upgrade</description>
              <state>running</state>
              <creationTime>1735000000</creationTime>
              <parent><name>snap-00</name></parent>
              <domain><name>secret-ignored</name></domain>
            </domainsnapshot>
            """;
        List<string[]> commands = [];
        FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.ConfigurationOnly, VirshVirtualMachineState.Shutoff, MakeDomainXml("web-01", uuid));
        VmSnapshotService service = new(
            virsh,
            new VirtualMachineLockManager(),
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (startInfo, _) =>
            {
                commands.Add(startInfo.ArgumentList.ToArray());
                return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
            });

        await ExpectThrowsAsync<ArgumentException>(() => service.CreateAsync("web-01", uuid, "../evil", "desc", CancellationToken.None));
        await ExpectThrowsAsync<ArgumentException>(() => service.CreateAsync("web-01", uuid, "bad name", "desc", CancellationToken.None));
        await ExpectThrowsAsync<ArgumentException>(() => service.CreateAsync("web-01", uuid, "snap-01", "line1\nline2", CancellationToken.None));
        await ExpectThrowsAsync<InvalidOperationException>(() => service.CreateAsync("web-01", uuid, "snap-01", "desc", CancellationToken.None));
        Assert(commands.Count == 0, "configOnly VM must be refused before running virsh snapshot command.");

        virsh.Ownership = VirtualMachineOwnership.Full;
        virsh.DomainXml = VmTemplateMetadata.Mark(MakeDomainXml("web-01", uuid), "web-01", uuid, DateTimeOffset.UtcNow);
        await ExpectThrowsAsync<InvalidOperationException>(() => service.CreateAsync("web-01", uuid, "snap-01", "desc", CancellationToken.None));
        Assert(commands.Count == 0, "Template VM must be refused before running virsh snapshot command.");

        virsh.DomainXml = MakeDomainXml("web-01", uuid);
        List<string[]> fullCommands = [];
        VmSnapshotService fullService = new(
            virsh,
            new VirtualMachineLockManager(),
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (startInfo, _) =>
            {
                string[] args = startInfo.ArgumentList.ToArray();
                fullCommands.Add(args);
                if (args.Contains("snapshot-list"))
                {
                    return Task.FromResult(new ExternalCommandResult(0, "snap-01\n", string.Empty));
                }

                if (args.Contains("snapshot-current"))
                {
                    return Task.FromResult(new ExternalCommandResult(0, "snap-01\n", string.Empty));
                }

                if (args.Contains("snapshot-dumpxml"))
                {
                    return Task.FromResult(new ExternalCommandResult(0, snapXml, string.Empty));
                }

                return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
            });
        VmSnapshotListResult listed = await fullService.ListAsync("web-01", uuid, CancellationToken.None);
        Assert(listed.Snapshots.Count == 1 && listed.Snapshots[0].Name == "snap-01" && listed.Snapshots[0].Description == "before upgrade" && listed.Snapshots[0].State == "running" && listed.Snapshots[0].CreatedAtUnixSeconds == 1735000000 && listed.Snapshots[0].IsCurrent && listed.Snapshots[0].ParentName == "snap-00", "Snapshot allowlist XML parsing mismatch.");

        fullCommands.Clear();
        VmSnapshotService createService = new(
            virsh,
            new VirtualMachineLockManager(),
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (startInfo, _) =>
            {
                string[] args = startInfo.ArgumentList.ToArray();
                fullCommands.Add(args);
                if (args.Contains("snapshot-dumpxml"))
                {
                    return Task.FromResult(new ExternalCommandResult(0, snapXml, string.Empty));
                }

                return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
            });
        VmSnapshotMutationResult created = await createService.CreateAsync("web-01", uuid, "snap-01", "before upgrade", CancellationToken.None);
        Assert(created.Snapshot.Name == "snap-01" && fullCommands.Any(cmd => cmd.Contains("snapshot-create-as")), "Full managed VM snapshot creation must invoke snapshot-create-as.");
    }

    private static async Task VerifyBackupBoundaryManifestAndDeleteProtectionAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kvm-backup-test-{Guid.NewGuid():N}");
        string vmRoot = Path.Combine(tempRoot, "vms");
        string backupRoot = Path.Combine(tempRoot, "backups");
        string uuid = Guid.NewGuid().ToString("D");
        string vmDir = Path.Combine(vmRoot, "web-01");
        Directory.CreateDirectory(vmDir);
        Directory.CreateDirectory(backupRoot);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(vmDir, ".managed-by-kvmcontrol"), uuid, Encoding.UTF8);
            string diskPath = Path.Combine(vmDir, "disk.qcow2");
            await File.WriteAllBytesAsync(diskPath, Encoding.UTF8.GetBytes("mock-qcow2-payload"));

            string baseXml = MakeDomainXml("web-01", uuid);
            string protectedXml = VmOperationsPolicy.Update(
                baseXml,
                "web-01",
                uuid,
                VmOperationsPolicy.Read(baseXml, "web-01", uuid).Revision,
                new VmPolicy(DeleteProtection: true));
            FakeVirshClient virsh = new(uuid, VirtualMachineOwnership.Full, VirshVirtualMachineState.Shutoff, baseXml);

            VmBackupService service = new(
                Options.Create(new BackupOptions { Enabled = true, BackupDirectory = backupRoot, MaxBackupsPerVm = 5 }),
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = vmRoot }),
                virsh,
                new VirtualMachineLockManager(),
                (startInfo, _) =>
                {
                    string[] args = startInfo.ArgumentList.ToArray();
                    string src = args[^2];
                    string dst = args[^1];
                    File.Copy(src, dst, overwrite: true);
                    return Task.FromResult(new ExternalCommandResult(0, string.Empty, string.Empty));
                });

            await ExpectThrowsAsync<ArgumentException>(() => service.CreateAsync("web-01", uuid, "../escape", "daily backup", CancellationToken.None));
            VmBackupMutationResult created = await service.CreateAsync("web-01", uuid, "bkp001", "daily backup", CancellationToken.None);
            Assert(created.Backup.BackupId == "bkp001" && created.Backup.SizeBytes > 0, "Backup creation must persist manifest and disk.");

            // Delete protection must block overwrite restore.
            virsh.DomainXml = protectedXml;
            await ExpectThrowsAsync<InvalidOperationException>(() => service.RestoreAsync("web-01", uuid, "bkp001", force: false, start: false, CancellationToken.None));

            // Tampering with disk content must fail SHA-256 verification during restore.
            virsh.DomainXml = baseXml;
            string backupDisk = Path.Combine(backupRoot, uuid, "bkp001", "disk.qcow2");
            byte[] originalBytes = await File.ReadAllBytesAsync(backupDisk);
            await File.WriteAllBytesAsync(backupDisk, Encoding.UTF8.GetBytes("tampered-payload"));
            await ExpectThrowsAsync<InvalidOperationException>(() => service.RestoreAsync("web-01", uuid, "bkp001", force: false, start: false, CancellationToken.None));

            // Restore original bytes and verify restore succeeds.
            await File.WriteAllBytesAsync(backupDisk, originalBytes);
            await File.WriteAllBytesAsync(diskPath, Encoding.UTF8.GetBytes("dirty-disk"));
            await service.RestoreAsync("web-01", uuid, "bkp001", force: false, start: false, CancellationToken.None);
            string restoredText = await File.ReadAllTextAsync(diskPath, Encoding.UTF8);
            Assert(restoredText == "mock-qcow2-payload", "Restore must atomically replace VM disk with verified backup.");

            // Unknown extra file in backup dir must NOT be deleted recursively.
            string unknownFile = Path.Combine(backupRoot, uuid, "bkp001", "keep-unknown.txt");
            await File.WriteAllTextAsync(unknownFile, "do-not-delete");
            await service.DeleteAsync("web-01", uuid, "bkp001", CancellationToken.None);
            Assert(File.Exists(unknownFile), "DeleteAsync must only delete known exact backup files.");
            Assert(!File.Exists(backupDisk), "DeleteAsync must remove verified disk.qcow2.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void VerifyBackupRetentionPruning()
    {
        DateTime now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        VmBackupRecordRow[] records =
        [
            new() { Id = "b1", CreatedAt = now.AddHours(-1), ExpiresAt = now.AddDays(10), State = "ready" },
            new() { Id = "b2", CreatedAt = now.AddHours(-2), ExpiresAt = now.AddDays(10), State = "ready" },
            new() { Id = "b3", CreatedAt = now.AddHours(-3), ExpiresAt = now.AddDays(-1), State = "ready" },
            new() { Id = "b4", CreatedAt = now.AddHours(-4), ExpiresAt = now.AddDays(10), State = "ready" },
        ];
        IReadOnlyList<VmBackupRecordRow> prunable = VmBackupStore.SelectPrunable(records, retentionCount: 2, now);
        Assert(prunable.Select(item => item.Id).SequenceEqual(["b3", "b4"]), "Retention pruning must drop expired and excess backups.");
    }

    private static string MakeDomainXml(string name, string uuid)
    {
        return $"<domain type='kvm'><name>{name}</name><uuid>{uuid}</uuid><memory unit='KiB'>1048576</memory><currentMemory unit='KiB'>1048576</currentMemory><vcpu>2</vcpu></domain>";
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

        public Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken)
        {
            State = action == VirshPowerAction.Start ? VirshVirtualMachineState.Running : VirshVirtualMachineState.Shutoff;
            return Task.FromResult(new VirshVirtualMachine("web-01", uuid, 1, State, 1024, 2, true));
        }

        public Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> GetDomainStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UndefineAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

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

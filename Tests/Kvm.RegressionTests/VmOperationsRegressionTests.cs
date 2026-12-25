extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Persistence;
using ClusterApp::Cluster.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Xml.Linq;

namespace Kvm.RegressionTests;

public static class VmOperationsRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _otherUuid = "22222222-2222-4222-8222-222222222222";
    private const string _boot = "33333333-3333-4333-8333-333333333333";

    public static async Task RunVmOperationsRegressionTestsAsync()
    {
        await VerifyPolicyAsync();
        await VerifyDeletionProtectionAsync();
        await VerifyBatchesAsync();
        await VerifyBootAsync();
        await VerifyLinuxFenceAsync();
        Console.WriteLine("PASS VM operations: policy preservation, UUID/revision, fail-closed deletion, ordered batch power, shutdown timeout, cancellation and boot fencing");
    }

    private static async Task VerifyPolicyAsync()
    {
        VmHost host = VmHost.Create();
        Guest guest = host.Add("alpha", _uuid);
        VmOperationsService service = host.Service();
        VmPolicySnapshot initial = await service.GetAsync("alpha", _uuid, CancellationToken.None);
        Assert(initial.Policy == new VmPolicy(), "Existing VMs must default to unprotected and autostart disabled.");
        XElement original = XElement.Parse(guest.Xml);
        VmPolicy desired = new(true, true, 7, 3, 12);
        VmPolicySnapshot saved = await service.UpdateAsync("alpha", _uuid, initial.Revision, desired, CancellationToken.None);
        XElement applied = XElement.Parse(guest.Xml);
        applied.Descendants(XName.Get("policy", VmOperationsPolicy.Namespace)).Remove();
        Assert(XNode.DeepEquals(original, applied), "A policy write must preserve the managed marker, foreign XML and all devices.");
        Assert(saved.Policy == desired && saved.Revision != initial.Revision, "Define must be read back and produce a new XML revision.");
        int writes = host.Defines;
        await RejectAsync(() => service.UpdateAsync("alpha", _uuid, initial.Revision, desired, CancellationToken.None));
        await RejectAsync(() => service.GetAsync("alpha", _otherUuid, CancellationToken.None));
        await RejectAsync(() => service.UpdateAsync("alpha", _uuid, saved.Revision, desired with { StartupOrder = 1000 }, CancellationToken.None));
        Assert(host.Defines == writes, "Stale revisions, UUID changes and invalid ranges must fail before define.");

        host.ApplyDefine = false;
        await RejectAsync(() => service.UpdateAsync("alpha", _uuid, saved.Revision, desired with { DeleteProtection = false }, CancellationToken.None));
        host.ApplyDefine = true;
        host.NativeAutostart = true;
        await RejectAsync(() => service.UpdateAsync("alpha", _uuid, saved.Revision, desired, CancellationToken.None));
        host.NativeAutostart = false;

        string valid = guest.Xml;
        XElement malformed = XElement.Parse(valid);
        foreach (Action<XElement> damage in new Action<XElement>[]
        {
            element => element.SetAttributeValue("uuid", _otherUuid),
            element => element.SetAttributeValue("version", "2"),
            element => element.SetAttributeValue("deleteProtection", "yes"),
            element => element.SetAttributeValue("shutdownTimeoutSeconds", "0"),
            element => element.SetAttributeValue("unexpected", "true"),
            element => element.Attribute("autoStart")!.Remove(),
            element => element.Add(new XElement("unknown")),
            element => element.Parent!.Add(new XElement(element)),
        })
        {
            XElement damaged = new(malformed);
            damage(damaged.Descendants(XName.Get("policy", VmOperationsPolicy.Namespace)).Single());
            guest.Xml = damaged.ToString();
            await RejectAsync(() => service.GetAsync("alpha", _uuid, CancellationToken.None));
        }

        guest.Xml = valid;
        guest.Xml = guest.Xml.Replace("<vcpu>2</vcpu>", "<vcpu>3</vcpu>", StringComparison.Ordinal);
        await RejectAsync(() => service.UpdateAsync("alpha", _uuid, saved.Revision, desired, CancellationToken.None));

        Guest configOnly = host.Add("config", _otherUuid, configOnly: true);
        XElement configBefore = XElement.Parse(configOnly.Xml);
        VmPolicySnapshot configPolicy = await service.GetAsync(configOnly.Name, configOnly.Uuid, CancellationToken.None);
        await service.UpdateAsync(configOnly.Name, configOnly.Uuid, configPolicy.Revision, desired, CancellationToken.None);
        XElement configAfter = XElement.Parse(configOnly.Xml);
        configAfter.Descendants(XName.Get("policy", VmOperationsPolicy.Namespace)).Remove();
        Assert(XNode.DeepEquals(configBefore, configAfter) && VirtualMachineOwnershipPolicy.GetOwnership(configOnly.Xml) == VirtualMachineOwnership.ConfigurationOnly, "Configuration-only policy writes must never claim devices or upgrade ownership.");

        VmHost adopted = VmHost.Create();
        Guest full = adopted.Add("full", _uuid, fullAdopted: true);
        VmPolicySnapshot fullPolicy = await adopted.Service().GetAsync(full.Name, full.Uuid, CancellationToken.None);
        await adopted.Service().UpdateAsync(full.Name, full.Uuid, fullPolicy.Revision, desired, CancellationToken.None);
        adopted.Store.Manifest = adopted.Store.Manifest! with { StorageFingerprint = new string('0', 64) };
        await RejectAsync(() => adopted.Service().GetAsync(full.Name, full.Uuid, CancellationToken.None));
    }

    private static async Task VerifyDeletionProtectionAsync()
    {
        foreach (bool full in new[] { false, true })
        {
            VmHost host = VmHost.Create();
            Guest guest = host.Add("protected", _uuid, fullAdopted: full);
            guest.Policy(new VmPolicy(DeleteProtection: true));
            VirtualMachineProvisioner provisioner = host.Provisioner();
            foreach (bool force in new[] { false, true })
            {
                foreach (bool storage in new[] { false, true })
                {
                    await RejectAsync(() => provisioner.DeleteAsync(guest.Name, force, storage, CancellationToken.None), "deletion protection");
                    await RejectAsync(() => provisioner.DeleteIfUuidMatchesAsync(guest.Name, guest.Uuid, force, storage, CancellationToken.None), "deletion protection");
                }
            }

            // Exercise the exact locked entry used by the durable receipt/lifecycle deletion path.
            MethodInfo entry = typeof(VirtualMachineProvisioner).GetMethod("DeleteWithNameLockHeldAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await RejectAsync(() => host.Locks.RunAsync(guest.Name, token => (Task)entry.Invoke(provisioner, [guest.Name, guest.Uuid, "receipt-id", true, true, token])!, CancellationToken.None), "deletion protection");
            Assert(host.Mutations.Count == 0 && guest.Exists && (!full || host.Store.Manifest!.Status == "active"), "Protection must reject native, full-adopted, forced and receipt deletes before host or manifest mutation.");

            guest.Xml = guest.Xml.Replace("deleteProtection=\"true\"", "deleteProtection=\"broken\"", StringComparison.Ordinal);
            await RejectAsync(() => provisioner.DeleteAsync(guest.Name, true, true, CancellationToken.None), "metadata");
            Assert(host.Mutations.Count == 0, "Malformed policy cannot be treated as deletion protection disabled.");
            guest.Xml = guest.Xml.Replace("deleteProtection=\"broken\"", "deleteProtection=\"false\"", StringComparison.Ordinal);
            await provisioner.DeleteAsync(guest.Name, false, false, CancellationToken.None);
            Assert(!guest.Exists && host.Mutations.SequenceEqual(["protected:undefine"]), "An explicit protection disable permits the existing safe deletion path.");
        }

        VmHost absent = VmHost.Create();
        string root = Path.Combine(Path.GetTempPath(), $"kvm-policy-absence-{Guid.NewGuid():N}");
        string storageDirectory = Path.Combine(root, "absent");
        Directory.CreateDirectory(storageDirectory);
        string ownedFile = Path.Combine(storageDirectory, ".managed-by-kvmcontrol");
        File.WriteAllText(ownedFile, _uuid);
        try
        {
            VirtualMachineProvisioner provisioner = new(Options.Create(new ProvisioningOptions { VirtualMachineDirectory = root }), absent.Client, absent.Locks, NullLogger<VirtualMachineProvisioner>.Instance);
            await RejectAsync(() => provisioner.DeleteIfUuidMatchesAsync("absent", _uuid, true, true, CancellationToken.None), "storage is preserved");
            Assert(File.Exists(ownedFile), "A missing persistent policy must not allow storage cleanup to bypass protection.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task VerifyBatchesAsync()
    {
        VmHost host = VmHost.Create();
        Guest alpha = host.Add("alpha", _uuid);
        Guest beta = host.Add("beta", _otherUuid, configOnly: true);
        alpha.Policy(new VmPolicy(StartupOrder: 20));
        beta.Policy(new VmPolicy(StartupOrder: 10, StartupDelaySeconds: 4, ShutdownTimeoutSeconds: 2));
        VmOperationTarget[] selection = [new(alpha.Name, alpha.Uuid), new(beta.Name, beta.Uuid)];
        IReadOnlyList<VmOperationResult> started = await host.Service().BatchAsync("start", selection, CancellationToken.None);
        Assert(started.All(result => result.Status == "succeeded") && host.Mutations.SequenceEqual(["beta:Start", "alpha:Start"]), "Batch starts must use saved ascending order, including configuration-only adopted VMs.");
        Assert(host.Delays.SequenceEqual([TimeSpan.FromSeconds(4)]), "The preceding started VM's saved delay must elapse before starting the next VM.");
        host.Mutations.Clear();
        host.Delays.Clear();
        beta.IgnoreShutdown = true;
        IReadOnlyList<VmOperationResult> stopped = await host.Service().BatchAsync("shutdown", selection, CancellationToken.None);
        Assert(host.Mutations.SequenceEqual(["alpha:Shutdown", "beta:Shutdown"]) && stopped.Single(result => result.Name == "beta").Status == "timedOut", "Shutdown runs in exact reverse order and waits for shutoff with per-VM timeout.");
        Assert(alpha.State == VirshVirtualMachineState.Shutoff && beta.State == VirshVirtualMachineState.Running && !host.Mutations.Any(value => value.Contains("ForceOff", StringComparison.Ordinal)), "A timeout must preserve real partial success without force-off or rollback.");

        host.Mutations.Clear();
        alpha.State = VirshVirtualMachineState.Running;
        alpha.IgnoreShutdown = true;
        alpha.Policy(new VmPolicy(StartupOrder: 20, ShutdownTimeoutSeconds: 2));
        beta.IgnoreShutdown = false;
        IReadOnlyList<VmOperationResult> afterTimeout = await host.Service().BatchAsync("shutdown", selection, CancellationToken.None);
        Assert(
            afterTimeout.Single(result => result.Name == "alpha").Status == "timedOut" && afterTimeout.Single(result => result.Name == "beta").Status == "succeeded"
            && host.Mutations.SequenceEqual(["alpha:Shutdown", "beta:Shutdown"]) && beta.State == VirshVirtualMachineState.Shutoff,
            "A per-VM shutdown timeout must be reported as timedOut while the next VM still shuts down successfully.");
        alpha.IgnoreShutdown = false;
        alpha.State = VirshVirtualMachineState.Shutoff;
        beta.State = VirshVirtualMachineState.Running;

        await RejectAsync(() => host.Service().BatchAsync("forceOff", selection, CancellationToken.None));
        await RejectAsync(() => host.Service().BatchAsync("start", [], CancellationToken.None));
        await RejectAsync(() => host.Service().BatchAsync("start", [selection[0], selection[0]], CancellationToken.None));
        VmOperationTarget[] tooMany = Enumerable.Range(0, 51).Select(index => new VmOperationTarget($"vm{index}", Guid.NewGuid().ToString("D"))).ToArray();
        await RejectAsync(() => host.Service().BatchAsync("start", tooMany, CancellationToken.None));

        host.Mutations.Clear();
        IReadOnlyList<VmOperationResult> partial = await host.Service().BatchAsync("start", [new(alpha.Name, _boot), new(beta.Name, beta.Uuid)], CancellationToken.None);
        Assert(partial.Single(result => result.Name == "alpha").Status == "failed" && partial.Single(result => result.Name == "beta").Status == "skipped" && host.Mutations.Count == 0, "Stale UUIDs and already running guests must not receive power commands.");

        alpha.State = VirshVirtualMachineState.Shutoff;
        beta.State = VirshVirtualMachineState.Shutoff;
        using CancellationTokenSource cancelled = new();
        host.OnDelay = () => cancelled.Cancel();
        IReadOnlyList<VmOperationResult> cancelledResults = await host.Service().BatchAsync("start", selection, cancelled.Token);
        Assert(cancelledResults.Single(result => result.Name == "beta").Status == "succeeded" && cancelledResults.Single(result => result.Name == "alpha").Status == "cancelled" && host.Mutations.SequenceEqual(["beta:Start"]), "Cancellation during a saved delay must retain the first success and never start later VMs.");

        host.Mutations.Clear();
        beta.State = VirshVirtualMachineState.Shutoff;
        host.OnDelay = () => alpha.Policy(new VmPolicy(StartupOrder: 1));
        IReadOnlyList<VmOperationResult> changed = await host.Service().BatchAsync("start", selection, CancellationToken.None);
        Assert(changed.Single(result => result.Name == "alpha").Status == "failed" && host.Mutations.SequenceEqual(["beta:Start"]), "Execution must recheck the saved policy revision after waiting for earlier VMs.");

        VmHost fullHost = VmHost.Create();
        Guest full = fullHost.Add("full", _uuid, fullAdopted: true);
        fullHost.Store.Manifest = fullHost.Store.Manifest! with { Status = "deleting" };
        IReadOnlyList<VmOperationResult> unsafeFull = await fullHost.Service().BatchAsync("start", [new(full.Name, full.Uuid)], CancellationToken.None);
        Assert(unsafeFull.Single().Status == "failed" && fullHost.Mutations.Count == 0, "A full-adopted VM with a stale manifest lifecycle must never be started.");

        VmHost uncertain = VmHost.Create();
        Guest first = uncertain.Add("first", _uuid);
        Guest second = uncertain.Add("second", _otherUuid);
        first.Policy(new VmPolicy(StartupOrder: 1, StartupDelaySeconds: 3));
        second.Policy(new VmPolicy(StartupOrder: 2));
        int attempts = 0;
        uncertain.BeforePower = () =>
        {
            if (++attempts == 1)
            {
                throw new InvalidOperationException("The host acknowledgement was lost.");
            }
        };

        IReadOnlyList<VmOperationResult> uncertainResults = await uncertain.Service().BatchAsync("start", [new(first.Name, first.Uuid), new(second.Name, second.Uuid)], CancellationToken.None);
        Assert(uncertainResults.First().Status == "unknown" && uncertainResults.Last().Status == "succeeded" && uncertain.Delays.SequenceEqual([TimeSpan.FromSeconds(3)]), "An unconfirmed start may already have applied and must retain the saved delay before the next VM.");
    }

    private static async Task VerifyBootAsync()
    {
        VmHost host = VmHost.Create();
        Guest enabled = host.Add("enabled", _uuid);
        Guest existing = host.Add("existing", _otherUuid);
        enabled.Policy(new VmPolicy(AutoStart: true));
        MemoryFence fence = new();
        BootSource source = new();
        VmOperationsBootService Boot(bool on = true)
        {
            return new(Options.Create(new VmOperationsBootOptions { Enabled = on }), source, fence, host.Client, host.Service(), NullLogger<VmOperationsBootService>.Instance);
        }

        await Boot(on: false).ProcessBootAsync(CancellationToken.None);
        Assert(fence.Claims == 0 && host.Mutations.Count == 0, "Host autostart must be independently disabled by default.");
        host.BeforePower = () => Assert(fence.Consumed.Contains(_boot), "A boot fence must be persisted before any power mutation.");
        await Boot().ProcessBootAsync(CancellationToken.None);
        Assert(host.Mutations.SequenceEqual(["enabled:Start"]) && existing.State == VirshVirtualMachineState.Shutoff, "Host boot starts only explicitly opted-in managed VMs.");
        enabled.State = VirshVirtualMachineState.Shutoff;
        await Boot().ProcessBootAsync(CancellationToken.None);
        Assert(enabled.State == VirshVirtualMachineState.Shutoff && host.Mutations.Count == 1, "Restarting an agent in the same host boot must not revive a manually stopped VM.");

        source.Boot = source.Boot with { BootId = _otherUuid, UptimeSeconds = 1000 };
        await Boot().ProcessBootAsync(CancellationToken.None);
        Assert(fence.Consumed.Contains(_otherUuid) && host.Mutations.Count == 1, "A late agent startup must consume the boot fence without starting VMs.");
        source.Boot = new(_uuid, 10);
        host.BeforePower = () => throw new InvalidOperationException("simulated command failure");
        await Boot().ProcessBootAsync(CancellationToken.None);
        host.BeforePower = null;
        int mutations = host.Mutations.Count;
        await Boot().ProcessBootAsync(CancellationToken.None);
        Assert(host.Mutations.Count == mutations && enabled.State == VirshVirtualMachineState.Shutoff, "Failed boot execution must remain fenced across another service instance.");
    }

    private static async Task VerifyLinuxFenceAsync()
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.WriteLine("SKIP Linux VM boot fence filesystem: Linux statx ownership and permission checks require Linux.");
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), $"kvm-boot-fence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string state = Path.Combine(root, "missing-parent", "state");
            IOptions<VmOperationsBootOptions> options = Options.Create(new VmOperationsBootOptions { StateDirectory = state });
            bool[] claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => new VmOperationsBootFence(options).TryClaim(_boot))));
            Assert(claims.Count(value => value) == 1 && !new VmOperationsBootFence(options).TryClaim(_boot), "Atomic create must allow exactly one instance and preserve the claim after reopening.");
            Assert(new VmOperationsBootFence(options).TryClaim(_otherUuid), "A distinct host boot may be claimed once.");
            File.SetUnixFileMode(state, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
            await RejectAsync(() => Task.Run(() => new VmOperationsBootFence(options).TryClaim(_uuid)));
            File.SetUnixFileMode(state, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string link = Path.Combine(root, "linked");
            Directory.CreateSymbolicLink(link, state);
            await RejectAsync(() => Task.Run(() => new VmOperationsBootFence(Options.Create(new VmOperationsBootOptions { StateDirectory = link })).TryClaim(_uuid)));
            Directory.Delete(link);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RejectAsync(Func<Task> work, string? message = null)
    {
        try
        {
            await work();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            Assert(message is null || exception.Message.Contains(message, StringComparison.OrdinalIgnoreCase), $"Expected rejection containing '{message}', got '{exception.Message}'.");
            return;
        }

        throw new InvalidOperationException("Expected the unsafe or stale VM request to be rejected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class MemoryFence : IVmBootFence
    {
        public HashSet<string> Consumed { get; } = [];

        public int Claims { get; private set; }

        public bool TryClaim(string bootId)
        {
            Claims++;
            return Consumed.Add(bootId);
        }
    }

    private sealed class BootSource : IVmHostBootSource
    {
        public VmHostBoot Boot { get; set; } = new(_boot, 10);

        public Task<VmHostBoot> ReadAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(Boot);
        }
    }

    public sealed class Guest(string name, string uuid, string xml)
    {
        public string Name { get; } = name;

        public string Uuid { get; } = uuid;

        public string Xml { get; set; } = xml;

        public bool Exists { get; set; } = true;

        public bool IgnoreShutdown { get; set; }

        public VirshVirtualMachineState State { get; set; } = VirshVirtualMachineState.Shutoff;

        public VirshVirtualMachine Vm()
        {
            VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.GetOwnership(Xml);
            return new(Name, Uuid, 1, State, 1024, 2, true, ConfigOnly: ownership == VirtualMachineOwnership.ConfigurationOnly, FullAdopted: ownership == VirtualMachineOwnership.AdoptedFull);
        }

        public void Policy(VmPolicy policy)
        {
            Xml = VmOperationsPolicy.Update(Xml, Name, Uuid, VmOperationsPolicy.Read(Xml, Name, Uuid).Revision, policy);
        }
    }

    public class VmHost : DispatchProxy, IVmOperationsCommands
    {
        private readonly Dictionary<string, Guest> _guests = new(StringComparer.Ordinal);
        private readonly TestClock _clock = new();

        public IVirshClient Client { get; private set; } = null!;

        public VirtualMachineLockManager Locks { get; } = new();

        public ManifestStore Store { get; } = new();

        public List<string> Mutations { get; } = [];

        public List<TimeSpan> Delays { get; } = [];

        public int Defines { get; private set; }

        public bool ApplyDefine { get; set; } = true;

        public bool NativeAutostart { get; set; }

        public Action? OnDelay { get; set; }

        public Action? BeforePower { get; set; }

        public static VmHost Create()
        {
            IVirshClient client = DispatchProxy.Create<IVirshClient, VmHost>();
            VmHost host = (VmHost)(object)client;
            host.Client = client;
            return host;
        }

        public Guest Add(string name, string uuid, bool configOnly = false, bool fullAdopted = false)
        {
            string marker = configOnly ? VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(uuid) : $"<managed xmlns=\"{VirtualMachineOwnershipPolicy.Namespace}\">{uuid}</managed>";
            if (fullAdopted)
            {
                Store.Manifest = new(uuid, _boot, name, FullAdoptionSafety.Fingerprint([]), [], "active");
                marker = VirtualMachineOwnershipPolicy.CreateFullAdoptionMarker(uuid, Store.Manifest.AdoptionId, Store.Manifest.StorageFingerprint);
            }

            Guest guest = new(name, uuid, $"<domain type=\"kvm\"><name>{name}</name><uuid>{uuid}</uuid><metadata>{marker}<foreign xmlns=\"urn:foreign\">preserve</foreign></metadata><memory unit=\"KiB\">1048576</memory><currentMemory unit=\"KiB\">1048576</currentMemory><vcpu>2</vcpu><devices><channel type=\"unix\"><target type=\"virtio\" name=\"org.qemu.guest_agent.0\" /></channel></devices></domain>");
            _guests.Add(name, guest);
            return guest;
        }

        public VmOperationsService Service()
        {
            return new(Client, this, Locks, Store, clock: _clock, delay: DelayAsync);
        }

        public VirtualMachineProvisioner Provisioner()
        {
            return new(Options.Create(new ProvisioningOptions()), Client, Locks, NullLogger<VirtualMachineProvisioner>.Instance, Store);
        }

        public Task<bool> IsNativeAutostartEnabledAsync(string uuid, CancellationToken cancellationToken)
        {
            return Task.FromResult(NativeAutostart);
        }

        public Task DefinePolicyAsync(string xml, CancellationToken cancellationToken)
        {
            Defines++;
            if (ApplyDefine)
            {
                _guests[XElement.Parse(xml).Element("name")!.Value].Xml = xml;
            }

            return Task.CompletedTask;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            string method = targetMethod!.Name;
            string reference = args?.FirstOrDefault() as string ?? string.Empty;
            Guest? guest = _guests.Values.SingleOrDefault(value => value.Exists && (value.Name == reference || value.Uuid == reference));
            switch (method)
            {
                case nameof(IVirshClient.ListVirtualMachinesAsync):
                    return Task.FromResult<IReadOnlyList<VirshVirtualMachine>>(_guests.Values.Where(value => value.Exists).Select(value => value.Vm()).ToArray());
                case nameof(IVirshClient.GetVirtualMachineAsync):
                case nameof(IVirshClient.GetDomainAsync):
                    return Task.FromResult(guest?.Vm());
                case nameof(IVirshClient.DomainExistsAsync):
                    return Task.FromResult(guest is not null);
                case nameof(IVirshClient.IsManagedAsync):
                    return Task.FromResult(guest is not null && VirtualMachineOwnershipPolicy.GetOwnership(guest.Xml) != VirtualMachineOwnership.None);
                case nameof(IVirshClient.GetOwnershipAsync):
                    return Task.FromResult(guest is null ? VirtualMachineOwnership.None : VirtualMachineOwnershipPolicy.GetOwnership(guest.Xml));
                case nameof(IVirshClient.DumpXmlAsync):
                    return Task.FromResult(new VirshDomainXml(guest!.Xml, VirshDomainXmlParser.Parse(guest.Xml)));
                case nameof(IVirshClient.HasDomainSnapshotsAsync):
                    return Task.FromResult(false);
                case nameof(IVirshClient.ChangePowerStateAsync):
                    BeforePower?.Invoke();
                    VirshPowerAction action = (VirshPowerAction)args![1]!;
                    Mutations.Add($"{guest!.Name}:{action}");
                    if (action == VirshPowerAction.Start)
                    {
                        guest.State = VirshVirtualMachineState.Running;
                    }
                    else if (action == VirshPowerAction.Shutdown && !guest.IgnoreShutdown)
                    {
                        guest.State = VirshVirtualMachineState.Shutoff;
                    }

                    return Task.FromResult(guest.Vm());
                case nameof(IVirshClient.UndefineIfUuidMatchesAsync):
                case nameof(IVirshClient.UndefinePreservingNvramIfUuidMatchesAsync):
                    Assert(guest!.Uuid == (string)args![1]!, "Undefine must retain the UUID binding.");
                    Mutations.Add($"{guest.Name}:undefine");
                    guest.Exists = false;
                    return Task.FromResult(true);
                default:
                    throw new NotSupportedException($"Unexpected fake host command {method}.");
            }
        }

        private Task DelayAsync(TimeSpan duration, CancellationToken token)
        {
            Delays.Add(duration);
            _clock.Advance(duration);
            OnDelay?.Invoke();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    public sealed class ManifestStore : IFullAdoptionStore
    {
        public FullAdoptionManifest? Manifest { get; set; }

        public Task<FullAdoptionManifest?> GetAsync(string uuid, CancellationToken cancellationToken)
        {
            return Task.FromResult(Manifest?.Uuid == uuid ? Manifest : null);
        }

        public Task<FullAdoptionManifest?> FindByNameAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Manifest?.Name == name ? Manifest : null);
        }

        public Task<FullAdoptionManifest> PrepareAsync(FullAdoptionManifest manifest, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task SetStatusAsync(string uuid, string adoptionId, string expectedStatus, string status, CancellationToken cancellationToken)
        {
            Assert(Manifest?.Uuid == uuid && Manifest.AdoptionId == adoptionId && Manifest.Status == expectedStatus, "Manifest transitions must compare identity and state.");
            Manifest = Manifest! with { Status = status };
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return _ticks;
        }

        public void Advance(TimeSpan duration)
        {
            _ticks += duration.Ticks;
        }
    }
}

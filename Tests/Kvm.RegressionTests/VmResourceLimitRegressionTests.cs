extern alias ClusterApp;

using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Persistence;
using ClusterApp::Cluster.Services;
using Control.Controllers;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using ControlLimits = Control.Services.VmResourceLimitService;

public static class VmResourceLimitRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _otherUuid = "22222222-2222-4222-8222-222222222222";
    private const string _mac = "52:54:00:ab:01:02";
    private const string _otherMac = "52:54:00:ab:01:03";

    public static async Task RunVmResourceLimitRegressionTestsAsync()
    {
        VerifyXmlPreservation();
        await VerifyRefusalsAsync();
        await VerifyPersistenceAndLiveAsync();
        await VerifyAdoptionAndConcurrencyAsync();
        await VerifyControlValidationAsync();
        Console.WriteLine("PASS VM resource limits: exact UUID/devices, XML preservation, units, ranges, stale revisions, ownership, partial live results and readback verification");
    }

    private static void VerifyXmlPreservation()
    {
        Fixture fixture = new();
        string before = fixture.Persistent.ToString();
        VmResourceLimitUpdate update = fixture.Update() with { InterfaceMac = _mac.ToUpperInvariant(), InboundMbps = 100, DiskTarget = "vdb", ReadIops = 1000 };
        XElement changed = XElement.Parse(VmResourceLimitXml.Mutate(before, update));
        Assert(VmResourceLimitXml.ToKiBPerSecond(100) == 12207 && VmResourceLimitXml.ToKiBPerSecond(1) == 122, "Mbps must use explicit decimal bit to KiB conversion, rounded down.");
        Assert(changed.Descendants("inbound").Single().Attribute("average")?.Value == "12207", "Set the selected interface average.");
        Assert(
            changed.Descendants("inbound").Single().Attribute("peak")?.Value == "25000"
            && changed.Descendants("inbound").Single().Attribute("burst")?.Value == "4096",
            "Keep the old peak and burst.");
        XElement expected = new(fixture.Persistent);
        StripSelectedTuning(expected);
        XElement actual = new(changed);
        StripSelectedTuning(actual);
        Assert(XNode.DeepEquals(expected, actual), "Keep UUID, metadata, sources, NVRAM, boot, addresses, aliases, devices and unrelated XML.");
        Assert(VmResourceLimitXml.Read(changed.ToString()).Disks.Single(item => item.DiskTarget == "vdb") is { ReadIops: 1000, WriteIops: 200, ReadBytesPerSecond: 8000000 }, "Null preserves all unrelated disk values.");

        VmResourceLimitUpdate remove = fixture.Update() with { DiskTarget = "vdb", ReadIops = 0 };
        XElement removed = XElement.Parse(VmResourceLimitXml.Mutate(before, remove));
        Assert(!removed.Descendants("read_iops_sec").Any() && removed.Descendants("write_iops_sec").Single().Value == "200", "Zero removes only the selected base limit.");
        XElement newNic = fixture.Persistent.Element("devices")!.Elements("interface").Last();
        newNic.Add(new XElement("bandwidth", new XElement("outbound", new XAttribute("average", 100))));
        XElement networkRemoved = XElement.Parse(VmResourceLimitXml.Mutate(fixture.Persistent.ToString(), fixture.Update() with { InterfaceMac = _otherMac, OutboundMbps = 0 }));
        Assert(!networkRemoved.Element("devices")!.Elements("interface").Last().Elements("bandwidth").Any(), "Zero removes an otherwise empty bandwidth element.");
    }

    private static async Task VerifyRefusalsAsync()
    {
        Fixture fixture = new();
        VmResourceLimitUpdate valid = fixture.Update() with { InterfaceMac = _mac, InboundMbps = 100 };
        foreach (VmResourceLimitUpdate invalid in new[]
        {
            valid with { Revision = "bad" }, valid with { Revision = new string('f', 64) },
            valid with { InterfaceMac = null }, valid with { InterfaceMac = "--unsafe" },
            valid with { InterfaceMac = "ff:ff:ff:ff:ff:ff" }, valid with { InterfaceMac = "00:00:00:00:00:00" },
            valid with { InterfaceMac = "52:54:00:00:00:99" }, valid with { DiskTarget = "vda" },
            valid with { InboundMbps = 1_000_001 }, valid with { InboundMbps = null },
            valid with { InboundMbps = 0 }, valid with { InboundMbps = 1000 },
            fixture.Update() with { DiskTarget = "vdb", ReadIops = 1_000_000_001 },
            fixture.Update() with { DiskTarget = "vdb", ReadBytesPerSecond = 1_125_899_906_842_625 },
            fixture.Update() with { DiskTarget = "vdb", TotalIops = 1000 },
            fixture.Update() with { DiskTarget = "vdb", TotalBytesPerSecond = 100000 },
            fixture.Update() with { DiskTarget = "sda", ReadIops = 1000 },
            fixture.Update() with { DiskTarget = "vdc", ReadIops = 1000 },
            fixture.Update() with { DiskTarget = "--disk", ReadIops = 1000 },
        })
        {
            await ExpectRefusalAsync(() => fixture.Service.UpdateAsync("vm", _uuid, invalid, default));
        }

        await ExpectRefusalAsync(() => fixture.Service.UpdateAsync("vm", _otherUuid, valid, default));
        await ExpectRefusalAsync(() => fixture.Service.UpdateAsync("replacement", _uuid, valid, default));
        await ExpectRefusalAsync(() => fixture.Service.GetAsync("vm", Guid.Empty.ToString(), default));
        Assert(fixture.Mutations.Count == 0, "Refused UUIDs, selectors, revisions, rates and combinations must issue no mutation.");

        foreach (Action<Fixture> makeUnsafe in new Action<Fixture>[]
        {
            item => item.Persistent.Element("devices")!.Add(new XElement(item.Persistent.Descendants("interface").First())),
            item => item.Persistent.Descendants("interface").First().SetAttributeValue("type", "direct"),
            item => item.Persistent.Descendants("inbound").Single().SetAttributeValue("floor", 50),
            item => item.Persistent.Descendants("disk").Single(disk => disk.Element("target")?.Attribute("dev")?.Value == "vdb").Add(new XElement("readonly")),
            item => item.Persistent.Descendants("disk").Single(disk => disk.Element("target")?.Attribute("dev")?.Value == "vdb").Add(new XElement("shareable")),
            item => item.Persistent.Descendants("iotune").Single().Add(new XElement("read_iops_sec_max", 10000)),
            item => item.Persistent.Descendants("iotune").Single().Add(new XElement("group_name", "shared-group")),
            item => item.Persistent.Element("devices")!.Add(new XElement(item.Persistent.Descendants("disk").First())),
            item => item.Persistent.Element("metadata")!.Elements().First().ReplaceWith(XElement.Parse(VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(_uuid))),
            item => item.Persistent.Element("metadata")!.Remove(),
            item => item.Persistent.Element("metadata")!.Elements().First().Value = _otherUuid,
            item => item.PersistentDomain = false,
        })
        {
            Fixture unsafeFixture = new();
            makeUnsafe(unsafeFixture);
            unsafeFixture.Live = new XElement(unsafeFixture.Persistent);
            string before = unsafeFixture.Persistent.ToString();
            await ExpectRefusalAsync(() => unsafeFixture.Service.UpdateAsync("vm", _uuid, unsafeFixture.Update() with { InterfaceMac = _mac, InboundMbps = 100, DiskTarget = "vdb", ReadIops = 1000, }, default));
            Assert(unsafeFixture.Mutations.Count == 0 && before == unsafeFixture.Persistent.ToString(), "Unsafe devices, advanced tuning and unmanaged/configOnly identity must remain untouched.");
        }
    }

    private static async Task VerifyPersistenceAndLiveAsync()
    {
        Fixture stopped = new() { Running = false };
        VmResourceLimitResult offline = await stopped.Service.UpdateAsync("vm", _uuid, stopped.Update() with { DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true }, default);
        Assert(offline.PersistentApplied && !offline.LiveApplied && offline.LiveMessage.Length > 0 && stopped.Mutations.Single()[0] == "define", "Offline persistence must not claim a live write.");
        Assert(stopped.LastStagingPath is not null && !File.Exists(stopped.LastStagingPath), "Remove private staging files after define.");

        Fixture online = new();
        VmResourceLimitResult applied = await online.Service.UpdateAsync("vm", _uuid, online.Update() with { InterfaceMac = _mac, InboundMbps = 100, DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true, }, default);
        Assert(applied.PersistentApplied && applied.LiveApplied && applied.LiveMessage.Length == 0, "Verified persistent and live updates report both results.");
        Assert(online.Mutations[1].SequenceEqual(["domiftune", _uuid, _mac, "--live", "--inbound", "12207,25000,4096"]), "Live network tuning must use UUID, exact MAC and preserved peak/burst.");
        Assert(
            online.Mutations[2].SequenceEqual([
                    "blkdeviotune", _uuid, "vdb", "--live", "--total-bytes-sec", "0", "--read-bytes-sec", "8000000", "--write-bytes-sec", "0",
                    "--total-iops-sec", "0", "--read-iops-sec", "1000", "--write-iops-sec", "200",
                ]),
            "Send all six effective live base fields so libvirt cannot reset a sibling limit.");
        await ExpectRefusalAsync(() => online.Service.UpdateAsync("vm", _uuid, new VmResourceLimitUpdate(offline.Limits.Revision, DiskTarget: "vdb", ReadIops: 2000), default));

        Fixture partial = new() { FailInterface = true };
        VmResourceLimitResult failed = await partial.Service.UpdateAsync("vm", _uuid, partial.Update() with { InterfaceMac = _mac, InboundMbps = 100, DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true, }, default);
        Assert(
            failed.PersistentApplied && !failed.LiveApplied && failed.LiveMessage.Contains("interface", StringComparison.Ordinal)
            && !failed.LiveMessage.Contains("PRIVATE", StringComparison.Ordinal) && partial.Mutations.Any(item => item[0] == "blkdeviotune"),
            "A live interface failure preserves persistence and independently tries disk tuning without leaking stderr.");

        foreach (Fixture unverified in new[] { new Fixture { IgnoreLive = true }, new Fixture { CancelLive = true } })
        {
            VmResourceLimitResult result = await unverified.Service.UpdateAsync("vm", _uuid, unverified.Update() with { DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true }, default);
            Assert(result.PersistentApplied && !result.LiveApplied, "Live acknowledgment without matching readback or cancellation cannot erase verified persistence.");
        }

        Fixture mismatch = new() { IgnoreDefine = true };
        VmResourceLimitResult unconfirmed = await mismatch.Service.UpdateAsync("vm", _uuid, mismatch.Update() with { DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true }, default);
        Assert(!unconfirmed.PersistentApplied && !unconfirmed.LiveApplied && mismatch.Mutations.Count == 1, "A persistent readback mismatch must prevent live changes and report the uncertainty.");

        Fixture replacement = new() { ReplaceAfterDefine = true };
        await ExpectRefusalAsync(() => replacement.Service.UpdateAsync("vm", _uuid, replacement.Update() with { DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true }, default));
        Assert(replacement.Mutations.Count == 1, "Never apply live limits to a replacement domain sharing the name.");

        Fixture drift = new();
        drift.Live.Descendants("disk").First().Element("source")!.SetAttributeValue("file", "/different.qcow2");
        VmResourceLimitResult divergent = await drift.Service.UpdateAsync("vm", _uuid, drift.Update() with { DiskTarget = "vdb", ReadIops = 1000, ApplyLive = true }, default);
        Assert(divergent.PersistentApplied && !divergent.LiveApplied && drift.Mutations.Count == 1, "Live disk source drift must prevent tuning the wrong device.");
    }

    private static async Task VerifyControlValidationAsync()
    {
        MethodInfo get = typeof(VmResourceLimitsController).GetMethod(nameof(VmResourceLimitsController.Get))!;
        MethodInfo put = typeof(VmResourceLimitsController).GetMethod(nameof(VmResourceLimitsController.Update))!;
        Assert(
            await AdminEndpointPermissionsRegressionTests.GetPermissionAsync<VmResourceLimitsController>(nameof(VmResourceLimitsController.Get)) == "vm.read"
            && await AdminEndpointPermissionsRegressionTests.GetPermissionAsync<VmResourceLimitsController>(nameof(VmResourceLimitsController.Update)) == "vm.configure"
            && get.GetCustomAttribute<HttpGetAttribute>()?.Template == "{node}/vms/{name}/limits"
            && put.GetCustomAttribute<HttpPutAttribute>()?.Template == "{node}/vms/{name}/limits",
            "Use node-scoped authenticated VM read/configure routes.");
        ControlLimits service = new(null!, null!);
        VmResourceLimitsController controller = new(service);
        Assert(await controller.Get("node", "vm", null, default) is JsonResult { StatusCode: 400 }, "Missing query UUID must be refused before resolving a node.");
        VmResourceLimitsUpdateRequest valid = new(_uuid, new string('a', 64), DiskTarget: "vdb", ReadIops: 1000);
        Assert(await controller.Update("node", "vm", _otherUuid, valid, default) is JsonResult { StatusCode: 400 }, "Query UUID and expectedUuid must agree.");
        AdminActor reader = new("reader", "reader", "Reader", "reader", true, []);
        AdminActor scoped = new("operator", "operator", "Operator", "operator", false, ["allowed"]);
        Assert(
            (await service.UpdateAsync("node", "vm", _uuid, valid, reader, default)).ErrorResult?.StatusCode == 403
            && (await service.UpdateAsync("node", "vm", _uuid, valid, scoped, default)).ErrorResult?.StatusCode == 403
            && (await service.GetAsync("node", "vm", _uuid, scoped, default)).ErrorResult?.StatusCode == 403,
            "Readers cannot write; out-of-scope identities cannot query or write, even through direct service calls.");
        foreach (VmResourceLimitsUpdateRequest invalid in new[]
        {
            valid with { Revision = "bad" }, valid with { DiskTarget = null }, valid with { ReadIops = ulong.MaxValue },
            valid with { TotalIops = 100 }, valid with { InterfaceMac = _mac }, valid with { ExpectedUuid = Guid.Empty.ToString() },
        })
        {
            Assert((await service.UpdateAsync("node", "vm", _uuid, invalid, reader, default)).ErrorResult?.StatusCode == 400, "Control validates typed input before opening databases or RPC.");
        }
    }

    private static async Task VerifyAdoptionAndConcurrencyAsync()
    {
        Fixture adopted = new() { Running = false };
        adopted.Adopt();
        VmResourceLimitResult applied = await adopted.Service.UpdateAsync("vm", _uuid, adopted.Update() with { DiskTarget = "vdb", ReadIops = 1000 }, default);
        Assert(applied.PersistentApplied && adopted.Adoptions.Manifest!.Resources.All(item => !item.Managed), "Full adoption may tune a verified attachment without acquiring ownership of retained storage.");
        foreach (Action<Fixture> invalidate in new Action<Fixture>[]
        {
            item => item.HasSnapshots = true,
            item => item.Adoptions.Manifest = item.Adoptions.Manifest! with { Status = "deleting" },
            item => item.Adoptions.Manifest = item.Adoptions.Manifest! with { Status = "prepared" },
            item => item.Adoptions.Manifest = null,
            item => item.Persistent.Descendants("disk").First().Element("source")!.SetAttributeValue("file", "/replaced.qcow2"),
        })
        {
            Fixture unsafeAdoption = new() { Running = false };
            unsafeAdoption.Adopt();
            invalidate(unsafeAdoption);
            await ExpectRefusalAsync(() => unsafeAdoption.Service.UpdateAsync("vm", _uuid, unsafeAdoption.Update() with { DiskTarget = "vdb", ReadIops = 1000 }, default));
            Assert(unsafeAdoption.Mutations.Count == 0, "FullAdoptionSafety must refuse snapshots, lifecycle conflicts, missing manifests and changed paths before define.");
        }

        Fixture concurrent = new() { Running = false };
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        concurrent.BeforeDefine = async () =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
        VmResourceLimitUpdate original = concurrent.Update() with { DiskTarget = "vdb", ReadIops = 1000 };
        Task<VmResourceLimitResult> first = concurrent.Service.UpdateAsync("vm", _uuid, original, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<VmResourceLimitResult> second = concurrent.Service.UpdateAsync("vm", _uuid, original with { ReadIops = 2000 }, default);
        Task<VmResourceLimitSnapshot> read = concurrent.Service.GetAsync("vm", _uuid, default);
        Assert(!second.IsCompleted && !read.IsCompleted, "Updates and reads must share the existing per-VM lifecycle/configuration lock.");
        release.TrySetResult();
        Assert((await first).PersistentApplied, "The first writer must verify its persistent change.");
        await ExpectRefusalAsync(() => second);
        Assert((await read).Disks.Single(item => item.DiskTarget == "vdb").ReadIops == 1000 && concurrent.Mutations.Count == 1, "A waiting stale writer must not overwrite the first update.");
    }

    private static void StripSelectedTuning(XElement xml)
    {
        xml.Descendants("interface").First().Elements("bandwidth").Remove();
        xml.Descendants("disk").First().Elements("iotune").Remove();
    }

    private static async Task ExpectRefusalAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or VirtualMachineNotFoundException)
        {
            return;
        }

        throw new InvalidOperationException("An unsafe resource limit request was accepted.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Live = new XElement(Persistent);
            VirshClient client = new(Options.Create(new LibvirtOptions()), RunAsync, Adoptions);
            Service = new VmResourceLimitService(client, client, new VirtualMachineLockManager(), Options.Create(new ProvisioningOptions()), NullLogger<VmResourceLimitService>.Instance, Adoptions);
        }

        public XElement Persistent { get; private set; } = XElement.Parse($"""
            <domain type="kvm">
              <name>vm</name><uuid>{_uuid}</uuid>
              <metadata><managed xmlns="urn:kvmcontrol:managed">{_uuid}</managed><custom xmlns="urn:fixture">keep</custom></metadata>
              <memory unit="KiB">1048576</memory><vcpu>2</vcpu><os><type>hvm</type><nvram>/keep.fd</nvram></os>
              <devices>
                <disk type="file" device="disk"><driver name="qemu" type="qcow2"/><source file="/keep.qcow2"/><target dev="vdb" bus="virtio"/><boot order="1"/>
                  <iotune><read_bytes_sec>8000000</read_bytes_sec><read_iops_sec>500</read_iops_sec><write_iops_sec>200</write_iops_sec></iotune>
                </disk>
                <disk type="file" device="cdrom"><source file="/keep.iso"/><target dev="sda"/><readonly/></disk>
                <disk type="file" device="disk"><source file="/readonly.raw"/><target dev="vdc"/><readonly/></disk>
                <interface type="bridge"><mac address="{_mac}"/><source bridge="br0"/><model type="virtio"/><alias name="net0"/>
                  <bandwidth><inbound average="10000" peak="25000" burst="4096"/></bandwidth>
                </interface>
                <interface type="bridge"><mac address="{_otherMac}"/><source bridge="br1"/></interface>
                <graphics type="vnc" port="5901" passwd="PRIVATE"/><controller type="usb"/>
              </devices>
            </domain>
            """);

        public XElement Live { get; set; }

        public VmResourceLimitService Service { get; }

        public FixtureAdoptionStore Adoptions { get; } = new();

        public List<string[]> Mutations { get; } = [];

        public bool Running { get; set; } = true;

        public bool PersistentDomain { get; set; } = true;

        public bool FailInterface { get; set; }

        public bool IgnoreDefine { get; set; }

        public bool IgnoreLive { get; set; }

        public bool CancelLive { get; set; }

        public bool ReplaceAfterDefine { get; set; }

        public bool HasSnapshots { get; set; }

        public Func<Task>? BeforeDefine { get; set; }

        public string? LastStagingPath { get; private set; }

        public VmResourceLimitUpdate Update()
        {
            return new VmResourceLimitUpdate(VirtualMachineOwnershipPolicy.Fingerprint(Persistent.ToString()));
        }

        public void Adopt()
        {
            VirshDomainDefinition definition = VirshDomainXmlParser.Parse(Persistent.ToString());
            List<FullAdoptionResource> resources = definition.Disks.Select(disk => new FullAdoptionResource(
                    disk.TargetDevice,
                    disk.SourceFile!,
                    $"{disk.Device}:{disk.SourceType}:{(disk.ReadOnly ? "ro" : "rw")}",
                    disk.DriverType ?? string.Empty,
                    false,
                    false,
                    "Retained",
                    string.Empty)).ToList();
            resources.Add(new FullAdoptionResource("nvram", definition.NvramPath!, "nvram", "raw", false, false, "Retained", string.Empty));
            string fingerprint = FullAdoptionSafety.Fingerprint(resources);
            string adoption = Guid.NewGuid().ToString("D");
            Adoptions.Manifest = new FullAdoptionManifest(_uuid, adoption, "vm", fingerprint, resources, "active");
            Persistent.Element("metadata")!.Elements().First().ReplaceWith(XElement.Parse(VirtualMachineOwnershipPolicy.CreateFullAdoptionMarker(_uuid, adoption, fingerprint)));
            Live = new XElement(Persistent);
        }

        private async Task<string> RunAsync(string program, IReadOnlyList<string> args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert(program == "virsh" && args[0] == "--connect", "Only the existing fixed virsh process runner may execute.");
            string[] command = args.Skip(2).ToArray();
            string output = string.Empty;
            if (command[0] == "dominfo")
            {
                Assert(Guid.TryParse(command[1], out _), "All identity reads must use UUID rather than domain name.");
                output = $"Name: vm\nUUID: {Persistent.Element("uuid")!.Value}\nState: {(Running ? "running" : "shut off")}\nPersistent: {(PersistentDomain ? "yes" : "no")}";
            }
            else if (command[0] == "dumpxml")
            {
                Assert(Guid.TryParse(command[^1], out _), "All XML reads must remain UUID-pinned.");
                output = (command.Contains("--inactive", StringComparer.Ordinal) ? Persistent : Live).ToString();
            }
            else if (command[0] == "define")
            {
                if (BeforeDefine is not null)
                {
                    await BeforeDefine();
                }

                Mutations.Add(command);
                LastStagingPath = command[1];
                XElement xml = XElement.Load(command[1]);
                Assert(xml.Element("uuid")?.Value == _uuid, "Define must preserve the exact UUID.");
                if (!IgnoreDefine)
                {
                    Persistent = xml;
                }

                if (ReplaceAfterDefine)
                {
                    Persistent.SetElementValue("uuid", _otherUuid);
                    Persistent.Element("metadata")!.Elements().First().Value = _otherUuid;
                    Live = new XElement(Persistent);
                }
            }
            else if (command[0] == "snapshot-list")
            {
                output = HasSnapshots ? "old-snapshot" : string.Empty;
            }
            else if (command[0] is "domiftune" or "blkdeviotune")
            {
                Assert(command[1] == _uuid && command.Contains("--live", StringComparer.Ordinal) && !command.Contains("--config", StringComparer.Ordinal), "Live writes must target only the expected UUID and live state.");
                Mutations.Add(command);
                if (CancelLive)
                {
                    throw new OperationCanceledException();
                }

                if (FailInterface && command[0] == "domiftune")
                {
                    throw new VirshCommandException(1, "PRIVATE host error");
                }

                if (!IgnoreLive)
                {
                    ApplyLive(command);
                }
            }
            else
            {
                throw new InvalidOperationException("Unexpected command in resource limit fixture.");
            }

            return output;
        }

        private void ApplyLive(string[] command)
        {
            if (command[0] == "domiftune")
            {
                XElement bandwidth = Live.Descendants("interface").Single(item => item.Element("mac")?.Attribute("address")?.Value == command[2]).Element("bandwidth")!;
                for (int index = 4; index < command.Length; index += 2)
                {
                    string direction = command[index][2..];
                    string[] values = command[index + 1].Split(',');
                    bandwidth.Element(direction)?.Remove();
                    if (values[0] != "0")
                    {
                        bandwidth.Add(new XElement(direction, new XAttribute("average", values[0]), new XAttribute("peak", values[1]), new XAttribute("burst", values[2])));
                    }
                }
            }
            else
            {
                XElement disk = Live.Descendants("disk").Single(item => item.Element("target")?.Attribute("dev")?.Value == command[2]);
                disk.Element("iotune")?.Remove();
                XElement tune = new("iotune");
                for (int index = 4; index < command.Length; index += 2)
                {
                    if (ulong.Parse(command[index + 1], CultureInfo.InvariantCulture) > 0)
                    {
                        tune.Add(new XElement(command[index][2..].Replace('-', '_'), command[index + 1]));
                    }
                }

                disk.Add(tune);
            }
        }
    }

    private sealed class FixtureAdoptionStore : IFullAdoptionStore
    {
        public FullAdoptionManifest? Manifest { get; set; }

        public Task<FullAdoptionManifest?> GetAsync(string uuid, CancellationToken cancellationToken)
        {
            return Task.FromResult(Manifest);
        }

        public Task<FullAdoptionManifest?> FindByNameAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Manifest);
        }

        public Task<FullAdoptionManifest> PrepareAsync(FullAdoptionManifest manifest, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("Limit changes must never prepare or mutate adoption ownership.");
        }

        public Task SetStatusAsync(string uuid, string adoptionId, string expectedStatus, string status, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("Limit changes must never change adoption lifecycle state.");
        }
    }
}

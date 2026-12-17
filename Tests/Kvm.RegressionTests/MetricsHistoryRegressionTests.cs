extern alias ClusterApp;

using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Response;
using Control.Services;
using Google.Protobuf;
using Kvm.Protos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentReply = ClusterApp::Kvm.Protos.NodeMetricsReply;
using AgentVm = ClusterApp::Kvm.Protos.VirtualMachineMetrics;

namespace Kvm.RegressionTests;

public static class MetricsHistoryRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _other = "22222222-2222-4222-8222-222222222222";
    private const string _foreign = "33333333-3333-4333-8333-333333333333";
    private const string _first = """
        Domain: 'guest'
          cpu.time=1000000000 vcpu.current=2 vcpu.maximum=8
          balloon.current=8192 balloon.maximum=16384 balloon.rss=2048
          net.count=2 net.0.name=vnet1 net.0.rx.bytes=50 net.0.tx.bytes=70 net.1.name=vnet2 net.1.rx.bytes=20 net.1.tx.bytes=0
          block.count=1 block.0.name=vda block.0.rd.bytes=1 block.0.wr.bytes=2 block.0.rd.reqs=3 block.0.wr.reqs=4
        """;

    private const string _second = """
        Domain: 'guest'
          cpu.time=3000000000 vcpu.current=2 vcpu.maximum=8
          balloon.current=8192 balloon.maximum=16384 balloon.available=8000 balloon.usable=3000
          net.count=2 net.0.name=vnet2 net.0.rx.bytes=50 net.0.tx.bytes=10 net.1.name=vnet1 net.1.rx.bytes=60 net.1.tx.bytes=80
          block.count=1 block.0.name=vda block.0.rd.bytes=401 block.0.wr.bytes=602 block.0.rd.reqs=6 block.0.wr.reqs=4
        """;

    public static async Task RunMetricsHistoryRegressionTestsAsync()
    {
        await RunPureAsync();
        await DatabaseFixture.RunAsync("VM metrics history", VerifyStorageAsync, control: true);
    }

    public static async Task RunPureAsync()
    {
        NodeMetricsIdentity identity = new(Guid.Parse(_uuid), 9, "guest");
        NodeMetricsSampler sampler = new();
        AgentVm first = Sample(sampler, identity, _first);
        Assert(!first.HasCpuUsageRatio && !first.HasRxBytesPerSecond && !first.HasReadIops && !first.HasMemoryUsedBytes, "First sample or balloon size alone must not imply usage.");
        Assert(first.AllocatedVirtualCpuCount == 2 && first.AllocatedMemoryBytes == 8192 * 1024, "Allocation must reflect current values.");
        AgentVm second = Sample(sampler, identity, _second);
        Assert(second.CpuUsageRatio == 0.5 && second.MemoryUsedBytes == 5000 * 1024, "CPU must use current guest vCPU count and memory must use guest statistics.");
        Assert(second.RxBytesPerSecond == 20 && second.TxBytesPerSecond == 10, "Device reorder must not affect network rates.");
        Assert(second.ReadBytesPerSecond == 200 && second.WriteBytesPerSecond == 300 && second.ReadIops == 1.5 && second.HasWriteIops && second.WriteIops == 0, "I/O must preserve true zeroes and fractional operations per second.");
        string partial = _second.Replace("rx.bytes=50", "rx.bytes=1").Replace("rx.bytes=60", "rx.bytes=800").Replace("rd.reqs=6", "rd.reqs=bad");
        AgentVm reset = Sample(sampler, identity, partial);
        Assert(!reset.HasRxBytesPerSecond && !reset.HasReadIops && reset.HasWriteIops, "Per-device resets cannot be masked by other counters.");
        Assert(!Sample(sampler, identity, _second).HasReadIops, "A missing counter must break the next delta.");
        Assert(!Sample(sampler, identity, _first).HasCpuUsageRatio, "CPU resets discard the previous baseline.");
        Assert(!Sample(sampler, identity with { DomainId = 10 }, _second).HasTxBytesPerSecond, "A new domain id starts a new baseline even with increasing counters.");
        Assert(!Sample(sampler, identity with { DomainId = 10, Uuid = Guid.Parse(_other) }, _second).HasCpuUsageRatio, "Names cannot carry baselines across VM replacement.");
        sampler.Append(new AgentReply(), [], [], TimeSpan.FromSeconds(2));
        Assert(!Sample(sampler, identity with { DomainId = 10, Uuid = Guid.Parse(_other) }, _second).HasCpuUsageRatio, "A missing guest must evict the baseline.");
        Assert(!Sample(sampler, identity, _second + " balloon.last-update=0").HasMemoryUsedBytes, "An unavailable balloon update cannot imply current memory.");
        Assert(!Sample(sampler, identity, _second.Replace("vcpu.current=2", "vcpu.current=4")).HasCpuUsageRatio, "A vCPU change invalidates the CPU window.");
        Assert(!Sample(sampler, identity, _second, 180).HasWriteIops, "Long gaps must not be bridged.");
        VerifyContract(second);
        await VerifyCollectorAsync();
        Console.WriteLine("PASS VM metrics identity, guest usage, device deltas, resets, gaps and JSON contract");
    }

    private static AgentVm Sample(NodeMetricsSampler sampler, NodeMetricsIdentity identity, string output, int seconds = 2)
    {
        AgentReply reply = new();
        sampler.Append(reply, [identity], NodeMetricsParser.ParseDomainStats(output), TimeSpan.FromSeconds(seconds));
        return reply.VirtualMachines.Single();
    }

    private static void VerifyContract(AgentVm sample)
    {
        AgentReply agent = new() { ManagedVirtualMachineCount = 2, ActiveVirtualMachineCount = 1, VirtualMachines = { sample } };
        NodeMetricsReply snapshot = NodeMetricsReply.Parser.ParseFrom(agent.ToByteArray());
        ClusterVirtualMachineSummaryResponse summary = ClusterMetricsAggregator.Summarize(snapshot);
        Assert(summary is { Count: 2, ActiveCount: 1, ManagedCount: 2 }, "Managed and active counts are independent.");
        Assert(ClusterMetricsAggregator.Summarize(new NodeMetricsReply()) is { Count: 0, ManagedCount: null, ActiveCount: null }, "Missing inventory must not report measured zeros.");
        MetricsStore store = new();
        store.RecordSuccess("node", snapshot, DateTimeOffset.UtcNow, "original");
        VirtualMachineResponse vm = new("guest", _uuid, 9, Control.Model.Response.VirtualMachineState.Running, 8, 2, true);
        NodeMetricsEntry entry = store.TryGet("node", "original", null)!;
        Assert(entry.Find(vm) is { RxBytesPerSecond: 20, WriteIops: 0 }, "Control must retain optional fields and real zeros across protobuf.");
        Assert(entry.Find(vm with { Id = 10 }) is null && entry.Find(vm with { Uuid = _other }) is null && store.TryGet("node", "replacement", null) is null, "Recreated nodes or VMs cannot inherit current measurements.");
        snapshot.VirtualMachines.Add(snapshot.VirtualMachines[0].Clone());
        Assert(ClusterMetricsAggregator.IndexByUuid(snapshot).Count == 0, "Ambiguous VM samples cannot be persisted or attached.");
        Assert(MetricsHistoryStore.IsSupportedWindow(1) && MetricsHistoryStore.IsSupportedWindow(24) && MetricsHistoryStore.IsSupportedWindow(168) && !MetricsHistoryStore.IsSupportedWindow(2), "Only supported windows are allowed.");
        MetricsHistoryPoint point = new(DateTimeOffset.UnixEpoch, null, null, null, 0, null, null, null, null);
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        JsonElement json = JsonSerializer.SerializeToElement(new MetricsHistoryResponse([point]), options).GetProperty("points")[0];
        Assert(json.EnumerateObject().Count() == 9 && json.GetProperty("at").GetDateTimeOffset() == point.At && json.GetProperty("txBytesPerSecond").GetDouble() == 0, "History uses ISO timestamps and exact point fields.");
        Assert(json.GetProperty("memoryUsedBytes").ValueKind == JsonValueKind.Null && json.GetProperty("readIops").ValueKind == JsonValueKind.Null, "Unknown fields stay explicit nulls.");
    }

    private static async Task VerifyCollectorAsync()
    {
        TestClock clock = new();
        int polls = 0;
        int inventoryReads = 0;
        Task<string> RunAsync(string executable, IReadOnlyList<string> command, CancellationToken token)
        {
            string uuid = command[^1];
            switch (command[2])
            {
                case "list":
                    inventoryReads++;
                    string id = inventoryReads == 6 ? "10" : "9";
                    return Task.FromResult($"{_uuid} {id} guest\n{_other} - stopped\n{_foreign} 7 foreign");
                case "domstats":
                    Assert(command.Contains("--interface") && command.Contains("--block"), "Request interface and block counters together.");
                    polls++;
                    return Task.FromResult((polls == 1 ? _first : _second) + "\nDomain: 'foreign'\n  cpu.time=10");
                case "dominfo":
                    if (polls == 4 && uuid == _foreign)
                    {
                        throw new InvalidOperationException("Simulated ownership error.");
                    }

                    string state = uuid == _other ? "shut off" : "running";
                    return Task.FromResult($"Name: guest\nUUID: {uuid}\nState: {state}\nPersistent: yes");
                case "dumpxml":
                    string marker = uuid == _foreign ? string.Empty : VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(uuid);
                    return Task.FromResult($"<domain><uuid>{uuid}</uuid><metadata>{marker}</metadata></domain>");
                default:
                    throw new InvalidOperationException("Unexpected metrics command.");
            }
        }

        VirshClient virsh = new(Options.Create(new LibvirtOptions()), RunAsync);
        NodeMetricsCollector collector = new(virsh, Options.Create(new ProvisioningOptions()), NullLogger<NodeMetricsCollector>.Instance, clock);
        AgentReply first = await collector.GetNodeMetricsAsync(default);
        Assert(first.ManagedVirtualMachineCount == 2 && first.ActiveVirtualMachineCount == 1 && first.VirtualMachines.Single().Uuid == _uuid, "Only verified UUIDs may contribute to inventory and metrics.");
        AgentReply duplicate = await collector.GetNodeMetricsAsync(default);
        Assert(polls == 1 && duplicate.SampledAtUnixMs == first.SampledAtUnixMs, "Overlapping polls must share one sample timestamp.");
        clock.Advance();
        AgentReply second = await collector.GetNodeMetricsAsync(default);
        Assert(second.VirtualMachines.Single().CpuUsageRatio == 0.5, "Duplicate polls cannot advance the baseline.");
        clock.Advance();
        AgentReply changed = await collector.GetNodeMetricsAsync(default);
        Assert(changed.VirtualMachines.Count == 0 && !changed.HasManagedVirtualMachineCount, "A runtime identity change during domstats must discard that sample.");
        clock.Advance();
        AgentReply partial = await collector.GetNodeMetricsAsync(default);
        Assert(partial.VirtualMachines.Single().Uuid == _uuid && !partial.HasManagedVirtualMachineCount, "Ownership failure must isolate the unverified VM and suppress incomplete counts.");
    }

    private static async Task VerifyStorageAsync(DatabaseFixture fixture)
    {
        await fixture.Control.MigrateAsync();
        DateTimeOffset now = new(2026, 1, 10, 14, 30, 45, TimeSpan.Zero);
        string node = Guid.NewGuid().ToString("N");
        string otherNode = Guid.NewGuid().ToString("N");
        await using ControlDbContext context = fixture.Control.CreateContext();
        foreach (string id in new[] { node, otherNode })
        {
            context.Nodes.Add(new NodeRow
            {
                Id = id,
                Name = "node-" + id,
                Address = "https://" + id + ".invalid",
                CreatedAt = now.UtcDateTime,
                UpdatedAt = now.UtcDateTime,
                Revision = 1,
            });
        }

        await context.SaveChangesAsync();
        MetricsHistoryStore store = new(fixture.Control);
        MetricsHistoryStore restarted = new(new ControlDatabase(fixture.ConnectionString));
        NodeMetricsReply earlier = Reply(now.AddSeconds(-20), _uuid, 0.1);
        NodeMetricsReply latest = Reply(now, _uuid, 0.2);
        await Task.WhenAll(store.RecordAsync(node, earlier, now, default), restarted.RecordAsync(node, latest, now, default));
        await restarted.RecordAsync(node, earlier, now, default);
        await restarted.RecordAsync(node, latest, now, default);
        await store.RecordAsync(node, Reply(now.AddMinutes(-2), _uuid, 0.3), now, default);
        await store.RecordAsync(node, Reply(now.AddHours(-2), _uuid, 0.4), now, default);
        await store.RecordAsync(node, Reply(now.AddHours(-26), _uuid, 0.5), now, default);
        await store.RecordAsync(node, Reply(now, _other, 0.6), now, default);
        await store.RecordAsync(otherNode, Reply(now, _uuid, 0.7), now, default);
        await store.RecordAsync(node, Reply(now, string.Empty, 0.8), now, default);
        Guid uuid = Guid.Parse(_uuid);
        MetricsHistoryResponse hour = await restarted.ReadAsync(node, uuid, 1, now, default);
        Assert(hour.Points.Count == 2 && hour.Points[0].CpuUsageRatio == 0.3 && hour.Points[1].CpuUsageRatio == 0.2, "Minute upserts must survive concurrent polling, replay, restart and same-name replacements.");
        Assert(hour.Points[1].At - hour.Points[0].At == TimeSpan.FromMinutes(2) && hour.Points[1].At.Second == 0, "Missing minutes are not filled or interpolated.");
        Assert(hour.Points[1] is { MemoryUsedBytes: null, TxBytesPerSecond: 0, ReadIops: null }, "Missing metrics cannot become zero or inherit earlier values.");
        Assert((await store.ReadAsync(node, uuid, 24, now, default)).Points.Count == 3 && (await store.ReadAsync(node, uuid, 168, now, default)).Points.Count == 4, "Window boundaries must isolate nodes and UUIDs.");
        Assert(await context.VmMetricsMinutes.CountAsync() == 6, "Repeated polls must be idempotent and blank UUIDs rejected.");
        await restarted.PruneAsync(now.AddHours(168), default);
        Assert(!await context.VmMetricsMinutes.AnyAsync(), "The expiration sweep must remove history at the retention boundary.");
    }

    private static NodeMetricsReply Reply(DateTimeOffset at, string uuid, double cpu)
    {
        VirtualMachineMetrics vm = new() { Name = "guest", Uuid = uuid, CpuUsageRatio = cpu, TxBytesPerSecond = 0 };
        if (cpu == 0.1)
        {
            vm.MemoryUsedBytes = 4096;
            vm.ReadIops = 2;
        }

        return new NodeMetricsReply { SampledAtUnixMs = at.ToUnixTimeMilliseconds(), VirtualMachines = { vm } };
    }

    private static void Assert(bool success, string message)
    {
        if (!success)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private long _seconds;

        public override long TimestampFrequency => 1;

        public override long GetTimestamp()
        {
            return _seconds;
        }

        public override DateTimeOffset GetUtcNow()
        {
            return DateTimeOffset.UnixEpoch.AddSeconds(_seconds);
        }

        public void Advance()
        {
            _seconds += 2;
        }
    }
}

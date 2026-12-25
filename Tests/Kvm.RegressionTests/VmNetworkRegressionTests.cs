extern alias ClusterApp;

using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Control.Controllers;
using Control.Data.Entity;
using Control.Ipam;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using AgentReply = ClusterApp::Kvm.Protos.VirtualMachineNetworkReply;

public static class VmNetworkRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _mac = "52:54:00:ab:01:02";
    private const string _query = """{"execute":"guest-network-get-interfaces"}""";
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static async Task RunVmNetworkRegressionTestsAsync()
    {
        MethodInfo get = typeof(VmNetworkController).GetMethod(nameof(VmNetworkController.Get))!;
        Assert(await AdminEndpointPermissionsRegressionTests.GetPermissionAsync<VmNetworkController>(nameof(VmNetworkController.Get)) == "vm.read" && get.GetCustomAttribute<HttpGetAttribute>()?.Template == "{node}/vms/{name}/network", "The network route must require VM read within node scope.");
        VmNetworkController controller = new(new VmNetworkService(null!, null!, null!));
        Assert(
            await controller.Get("node", "vm", null, default) is JsonResult { StatusCode: 400 }
            && await controller.Get("node", "vm", Guid.Empty.ToString(), default) is JsonResult { StatusCode: 400 },
            "Require a UUID before resolving the node.");
        VerifyPlans();
        await VerifyBatchIdentityAsync();
        await VerifyGuestAsync();
        Console.WriteLine("PASS VM network: authorized plans, guest channel, managed identity, fixed read, bounded parsing and failure isolation");
    }

    private static async Task VerifyBatchIdentityAsync()
    {
        IpamStore store = new(null!, null!, new EphemeralDataProtectionProvider(), Options.Create(new IpamOptions()));
        AdminActor admin = new("admin-id", "admin", "Admin", "administrator", true, []);
        NodeResource node = new("n1", "node", "Node", "unused", null, null, true, false, false, true, 1, default, default, null);
        VirtualMachineResponse vm = new("vm", _uuid, 1, VirtualMachineState.Running, 1024, 1, true);
        Assert((await store.ReadPrimaryIpsAsync(node, [vm], admin)).Count == 0, "An unbound node cannot supply a plan.");
        node = node with { AgentId = Guid.NewGuid().ToString("D") };
        IReadOnlyList<VirtualMachineResponse> invalid = [vm with { NodeId = "n2" }, vm with { Uuid = "bad" }, vm with { Uuid = Guid.Empty.ToString() }];
        Assert((await store.ReadPrimaryIpsAsync(node, invalid, admin)).Count == 0, "Ignore invalid and cross-node inventory entries before querying plans.");
    }

    private static async Task VerifyGuestAsync()
    {
        VirtualMachineProvisionRequest request = new("vm", 1024, 1, "base", "br0", _mac, new CloudInitConfiguration("u", [], "dhcp", string.Empty, [], string.Empty), false);
        MethodInfo create = typeof(VirtualMachineProvisioner).GetMethod("CreateDomainXml", BindingFlags.Static | BindingFlags.NonPublic)!;
        XElement domain = XElement.Parse((string)create.Invoke(null, [request, _uuid, "code", "vars", "disk", "seed"])!);
        XElement balloon = domain.Element("devices")!.Elements("memballoon").Single();
        Assert(balloon.Attribute("model")?.Value == "virtio" && balloon.Element("stats")?.Attribute("period")?.Value == "10", "New guests must request periodic memory statistics.");
        XElement channel = domain.Element("devices")!.Elements("channel").Single();
        Assert(
            channel.Attribute("type")?.Value == "unix" && channel.Element("target")?.Attribute("type")?.Value == "virtio"
            && channel.Element("target")?.Attribute("name")?.Value == "org.qemu.guest_agent.0",
            "New guests must have exactly one guest agent channel.");
        string state = "running";
        VirshClient virsh = new(Options.Create(new LibvirtOptions()), (program, args, _) =>
        {
            Assert(program == "virsh" && args[^1] == _uuid, "Use UUID for all domain reads.");
            return Task.FromResult(args[2] switch
            {
                "dominfo" => $"Name: vm\nUUID: {_uuid}\nState: {state}\nPersistent: yes",
                "dumpxml" => domain.ToString(),
                _ => throw new InvalidOperationException("Unexpected domain command."),
            });
        });
        int calls = 0;
        ProcessStartInfo? command = null;
        string payload = """
            {"return":[{"name":"eth0","hardware-address":"52:54:00:AB:01:02","extra":"PRIVATE","ip-addresses":[
              {"ip-address-type":"ipv4","ip-address":"192.0.2.10","prefix":24},
              {"ip-address-type":"ipv6","ip-address":"2001:db8::2","prefix":64},
              {"ip-address-type":"ipv4","ip-address":"192.0.2.11","prefix":33},
              {"ip-address-type":"ipv4","ip-address":"PRIVATE","prefix":24}]},{"name":"bad/PRIVATE"}]}
            """;
        GuestNetworkReader reader = new(virsh, "qemu:///fixture", (start, token) =>
        {
            command = start;
            calls++;
            token.ThrowIfCancellationRequested();
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(payload));
        });
        Guid id = Guid.Parse(_uuid);
        AgentReply online = await reader.ReadAsync("vm", id, default);
        Assert(command is { FileName: "virsh", UseShellExecute: false } && command.ArgumentList.SequenceEqual(["--connect", "qemu:///fixture", "qemu-agent-command", _uuid, "--timeout", "2", _query]), "The agent query must be fixed, bounded and UUID-pinned.");
        Assert(
            online.GuestAgent == "online" && online.Bridge == "br0" && online.Mac == _mac && online.ObservedAtUnixMs > 0
            && online.Interfaces.Single().Mac == _mac && online.Interfaces[0].Addresses.SequenceEqual(["192.0.2.10/24", "2001:db8::2/64"])
            && !online.ToString().Contains("PRIVATE", StringComparison.Ordinal),
            "Only typed network observations may leave Cluster.");

        foreach (string bad in new[] { "not json", """{"error":{"desc":"PRIVATE"}}""", new string(' ', 65537) + """{"return":[]}""" })
        {
            payload = bad;
            AgentReply failed = await reader.ReadAsync("vm", id, default);
            Assert(failed.GuestAgent == "unavailable" && failed.Interfaces.Count == 0 && failed.Mac == _mac, "Malformed or excessive payloads must fail locally.");
        }

        GuestNetworkReader timeout = new(virsh, "qemu:///fixture", (_, _) => throw new OperationCanceledException());
        Assert((await timeout.ReadAsync("vm", id, default)).GuestAgent == "unavailable", "An agent timeout must preserve domain data.");
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await ExpectAsync<OperationCanceledException>(() => timeout.ReadAsync("vm", id, cancelled.Token));
        int before = calls;
        state = "shut off";
        Assert((await reader.ReadAsync("vm", id, default)).GuestAgent == "offline", "A stopped VM must not be probed.");
        state = "running";
        channel.Element("target")!.SetAttributeValue("state", "disconnected");
        Assert((await reader.ReadAsync("vm", id, default)).GuestAgent == "unavailable", "Disconnected guest agent channel is unavailable.");
        channel.Remove();
        Assert((await reader.ReadAsync("vm", id, default)).GuestAgent == "notConfigured", "A pre-existing VM without a channel remains untouched.");
        domain.Element("devices")!.Add(channel);
        channel.Element("target")!.SetAttributeValue("state", "connected");
        await ExpectAsync<InvalidOperationException>(() => reader.ReadAsync("replacement", id, default));
        domain.Element("metadata")!.Remove();
        await ExpectAsync<VirtualMachineNotFoundException>(() => reader.ReadAsync("vm", id, default));
        Assert(before == calls, "No guest call is allowed for absent channels, offline guests or failed identity checks.");
    }

    private static void VerifyPlans()
    {
        EphemeralDataProtectionProvider provider = new();
        IpamStore store = new(null!, null!, provider, Options.Create(new IpamOptions()));
        AdminActor owner = new("user", "user", "User", "reader", false, ["node"]) { ImageVersionIds = ["image"], IpPoolIds = ["pool"] };
        IpamNetworkSnapshot network = new("pool", "192.0.2.10", 24, "192.0.2.1", ["192.0.2.53"], [], "br0");
        CreationIntentRow row = new()
        {
            NodeName = "node",
            VmName = "vm",
            PlannedUuid = _uuid,
            ActorId = owner.Id,
            State = "bound",
            Mac = _mac,
            ImageVersionId = "image",
            BindingId = "binding",
            NetworkJson = JsonSerializer.Serialize(network, _json),
        };
        MethodInfo plan = typeof(IpamStore).GetMethod("ReadPlan", BindingFlags.NonPublic | BindingFlags.Instance)!;
        MethodInfo map = typeof(VmNetworkService).GetMethod("ToResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
        Kvm.Protos.VirtualMachineNetworkReply guest = new() { Uuid = _uuid, GuestAgent = "online", Mac = _mac, Bridge = "br0", ObservedAtUnixMs = 1234 };
        guest.Interfaces.Add(new Kvm.Protos.GuestNetworkInterface { Name = "eth0", Mac = _mac, Addresses = { "192.0.2.99/24" } });
        VmNetworkResponse Read(AdminActor actor)
        {
            return (VmNetworkResponse)map.Invoke(null, [guest, plan.Invoke(store, [row, actor])])!;
        }

        VmNetworkResponse allowed = Read(owner);
        Assert(
            allowed is { Source: "ipam", Address: "192.0.2.10/24", Gateway: "192.0.2.1" } && allowed.DnsServers.Single() == "192.0.2.53"
            && allowed.Interfaces.Single().Addresses.Single() == "192.0.2.99/24",
            "Keep creation snapshot and observed addresses distinct.");
        foreach (AdminActor denied in new[] { owner with { Id = "other" }, owner with { IpPoolIds = [] }, owner with { ImageVersionIds = [] }, owner with { Nodes = [] }, owner with { Permissions = ["vm.read", "images.read"] } })
        {
            VmNetworkResponse response = Read(denied);
            Assert(response is { Source: "unknown", Address: null, Gateway: null } && response.DnsServers.Count == 0, "Original actor, pool, image and node scopes must all hold.");
        }

        row.State = "released";
        Assert(Read(owner).Source == "unknown", "A released plan must not survive name reuse.");
        row.State = "bound";
        row.BindingId = null;
        row.NetworkJson = null;
        IDataProtector protector = provider.CreateProtector("KvmControl.CreationIntent.Request.v1");
        void SetRequest(string address, string? unmanaged)
        {
            row.UnmanagedAddress = unmanaged;
            CloudInitRequest cloud = new("u", ["PRIVATE"], address, "198.51.100.1", ["198.51.100.53"], null);
            CreateVirtualMachineRequest request = new("vm", 1024, 1, "base", "br0", _mac, cloud, false) { ImageVersionId = "image", AllowUnmanagedStaticAddress = unmanaged is not null };
            IpamCreationEnvelope envelope = new(row.CreationId, _uuid, row.AgentId, _mac, "image", row.ImageHash, null, JsonSerializer.Serialize(request, _json)) { UnmanagedAddress = unmanaged };
            row.RequestCipher = protector.Protect(JsonSerializer.Serialize(envelope, _json));
        }

        SetRequest("dhcp", null);
        guest.GuestAgent = "unavailable";
        VmNetworkResponse dhcp = Read(owner);
        string json = JsonSerializer.Serialize(dhcp, _json);
        Assert(
            dhcp.Source == "dhcp" && dhcp.Interfaces.Count == 0 && json.Contains("\"address\":null", StringComparison.Ordinal)
            && json.Contains("\"gateway\":null", StringComparison.Ordinal) && !json.Contains("PRIVATE", StringComparison.Ordinal),
            "DHCP has explicit nulls and no raw request fields.");
        SetRequest("198.51.100.12/26", "198.51.100.12");
        AdminActor admin = new("admin", "admin", "Admin", "administrator", true, []);
        Assert(Read(owner).Source == "unknown" && Read(admin) is { Source: "static", Address: "198.51.100.12/26", Gateway: "198.51.100.1" }, "Only administrators can view unmanaged static plans.");
        row.RequestCipher = "invalid";
        Assert(Read(admin).Source == "unknown", "Unreadable protected requests cannot supply plan details.");
    }

    private static async Task ExpectAsync<T>(Func<Task> action)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

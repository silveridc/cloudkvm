using Control.Interface;
using Control.Model.Options;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

public static class VmResourceLimitControlRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _agent = "33333333-3333-4333-8333-333333333333";
    private const string _revision = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static Task RunVmResourceLimitControlRegressionTestsAsync()
    {
        return DatabaseFixture.RunAsync("VM resource limits pinned Control RPC", VerifyAsync, control: true);
    }

    private static async Task VerifyAsync(DatabaseFixture database)
    {
        AdminActor actor = new("admin", "root", "Administrator", "administrator", true, []);
        ResourceStore resources = new(database.Control, new EphemeralDataProtectionProvider(), Options.Create(new ClustersOptions()));
        await resources.InitializeAsync();
        NodeResource node = await resources.SaveNodeAsync(null, new NodeInput("limit-node", "Limits", "https://localhost:1", null, null, true, false, false, "fixture"), actor, "limit-node-create", default);
        node = await resources.BindAgentAsync(node.Id, node.Revision, _agent, actor, "limit-node-bind", default);
        FixtureFactory clients = new(node.Id);
        VmResourceLimitService service = new(resources, clients);
        AdminServiceResult<VmResourceLimitsResponse> read = await service.GetAsync(node.Name, "vm", _uuid, actor, default);
        Assert(read.Data is { NodeId: var id, AgentId: _agent } && id == node.Id && read.Data.Interfaces[0].InboundMbps == 99.999744m, "Project the immutable node/agent binding and actual quantized Mbps.");
        VmResourceLimitsUpdateRequest update = new(_uuid, _revision, DiskTarget: "vdb", TotalIops: 0, ReadIops: 1000, ApplyLive: true);
        AdminServiceResult<VmResourceLimitsUpdateResponse> written = await service.UpdateAsync(node.Name, "vm", _uuid, update, actor, default);
        Assert(written.Data is { PersistentApplied: true, LiveApplied: false, LiveMessage: "disk live failure" }, "Retain auditable partial success through Control.");
        Assert(clients.LastUpdate is { HasTotalIops: true, TotalIops: 0, HasReadIops: true, ReadIops: 1000, HasWriteIops: false, HasInboundMbps: false, ExpectedUuid: _uuid, ExpectedAgentId: _agent }, "Preserve protobuf presence so explicit zero and null remain different.");

        clients.WrongAgent = true;
        Assert((await service.GetAsync(node.Name, "vm", _uuid, actor, default)).ErrorResult?.StatusCode == 409, "A reply from a different agent cannot be attributed to this node.");
        clients.WrongAgent = false;
        clients.WrongUuid = true;
        Assert((await service.UpdateAsync(node.Name, "vm", _uuid, update, actor, default)).ErrorResult?.StatusCode == 409, "Never accept a replacement VM reply.");
        clients.WrongUuid = false;
        clients.UnavailableBinding = true;
        int calls = clients.RpcCalls;
        Assert((await service.UpdateAsync(node.Name, "vm", _uuid, update, actor, default)).ErrorResult?.StatusCode == 409 && clients.RpcCalls == calls, "Refuse unavailable identity-pinned clients without falling back to the name overload.");

        node = await resources.SaveNodeAsync(node.Id, new NodeInput(node.Name, node.DisplayName, node.Address, null, null, true, true, false, null, node.Revision), actor, "limit-node-maintenance", default);
        Assert((await service.UpdateAsync(node.Name, "vm", _uuid, update, actor, default)).ErrorResult?.StatusCode == 409 && clients.RpcCalls == calls, "Maintenance must block host writes before RPC.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FixtureFactory(string nodeId) : IClusterClientFactory
    {
        public bool WrongAgent { get; set; }

        public bool WrongUuid { get; set; }

        public bool UnavailableBinding { get; set; }

        public int RpcCalls { get; set; }

        public UpdateVirtualMachineResourceLimitsRequest? LastUpdate { get; set; }

        public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? client)
        {
            throw new InvalidOperationException("A resource limit request must never use the unpinned client overload.");
        }

        public bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? client)
        {
            Assert(node == "limit-node" && expectedNodeId == nodeId && expectedAgentId == _agent, "Resolve every resource limit RPC with fixed nodeId and agentId.");
            client = UnavailableBinding ? null : new ClusterAgent.ClusterAgentClient(new FixtureInvoker(this));
            return client is not null;
        }
    }

    private sealed class FixtureInvoker(FixtureFactory fixture) : CallInvoker
    {
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            fixture.RpcCalls++;
            VirtualMachineResourceLimitsReply limits = new()
            {
                Name = "vm",
                Uuid = fixture.WrongUuid ? Guid.NewGuid().ToString("D") : _uuid,
                AgentId = fixture.WrongAgent ? Guid.NewGuid().ToString("D") : _agent,
                Revision = _revision,
            };
            limits.Interfaces.Add(new VmInterfaceResourceLimits { InterfaceMac = "52:54:00:ab:01:02", InboundKibPerSecond = 12207 });
            object reply;
            if (request is GetVirtualMachineResourceLimitsRequest get)
            {
                Assert(get.ExpectedUuid == _uuid && get.ExpectedAgentId == _agent && method.Name == "GetVirtualMachineResourceLimits", "Pin the read request to the expected VM and agent.");
                reply = limits;
            }
            else if (request is UpdateVirtualMachineResourceLimitsRequest put)
            {
                fixture.LastUpdate = put;
                reply = new UpdateVirtualMachineResourceLimitsReply { Limits = limits, PersistentApplied = true, LiveApplied = false, LiveMessage = "disk live failure" };
            }
            else
            {
                throw new InvalidOperationException("Unexpected RPC type.");
            }

            return new AsyncUnaryCall<TResponse>(Task.FromResult((TResponse)reply), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }
    }
}

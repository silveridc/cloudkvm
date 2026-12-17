using Control.Data.Context;
using Control.Images;
using Control.Interface;
using Control.Ipam;
using Control.Model.Options;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using CreateRequest = Control.Model.Requests.CreateVirtualMachineRequest;
using RpcCreateRequest = Kvm.Protos.CreateVirtualMachineRequest;

public static class VmCreationCoordinatorRegressionTests
{
    private const string _password = "Creation-regression-password-33de";
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static async Task RunVmCreationCoordinatorRegressionTestsAsync()
    {
        await DatabaseFixture.RunAsync("creation observation-only reconcile", RunDatabaseAsync, control: true);
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ControlDatabase sql = fixture.Control;
        AccessStore access = new(sql, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminActor admin = (await access.LoginAsync("root", _password, "creation-root") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
        ResourceStore resources = new(sql, protection, Options.Create(new ClustersOptions()));
        await resources.InitializeAsync();
        NodeResource node = await resources.SaveNodeAsync(null, new NodeInput("creation-node", "Creation test node", "https://127.0.0.1:1", null, null, true, false, false, "test-rpc-token"), admin, "creation-setup", CancellationToken.None);
        string agent = Guid.NewGuid().ToString("D");
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_node_agents(node_id,agent_id) VALUES(@node,@agent)", CancellationToken.None, ("node", node.Id), ("agent", agent));
        }

        ImageArtifactStore images = new(sql, access, resources, Options.Create(new ImageArtifactOptions()));
        await images.InitializeAsync();
        string imageId = Guid.NewGuid().ToString("N");
        string hash = new('a', 64);
        ImageVersion version = new(imageId, "Creation regression image", "linux", "x86_64", hash, 1048576, 1073741824, "img_" + imageId + ".qcow2", ImageVersionStatus.Ready, true, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        ImageNodeReplica replica = new(imageId, node.Id, node.Name, agent, version.FileName, hash, version.SizeBytes, version.VirtualSizeBytes, ImageReplicaStatus.Ready, "test-file-identity", "test-v1", 1, DateTimeOffset.UtcNow);
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_image_versions(version_id,enabled,state,revision,payload,created_at,updated_at) VALUES(@id,TRUE,'Ready',1,@payload,@now,@now)", CancellationToken.None, ("id", imageId), ("payload", JsonSerializer.Serialize(version, _json)), ("now", DateTime.UtcNow));
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_image_replicas(version_id,node_id,agent_id,state,revision,payload,observed_at) VALUES(@id,@node,@agent,'Ready',1,@payload,@now)", CancellationToken.None, ("id", imageId), ("node", node.Id), ("agent", agent), ("payload", JsonSerializer.Serialize(replica, _json)), ("now", DateTime.UtcNow));
        }

        IpamStore ipam = new(sql, access, protection, Options.Create(new IpamOptions()));
        await ipam.InitializeAsync();
        IpamPool pool = await ipam.SavePoolAsync(null, new IpamPoolInput("Creation pool", "192.0.2.0/24", "192.0.2.1", [], [], true, [new IpamNodeBindingInput(node.Id, "br0")]), admin, "creation-pool");
        await ipam.RegisterAddressesAsync(pool.Id, new IpamAddressRegistration(["192.0.2.10", "192.0.2.11"], pool.Revision), admin, "creation-addresses");
        FixtureInvoker invoker = new(agent);
        FixtureFactory factory = new(node, agent, invoker);
        VmCreationCoordinator coordinator = new(ipam, images, resources, access, factory, new AuditWriter(sql), NullLogger<VmCreationCoordinator>.Instance);
        CreateRequest request = new("queued-vm", 2048, 2, version.FileName, "br0", string.Empty, new CloudInitRequest("test-user", [], "dhcp", null, null, null), false)
        {
            ImageVersionId = imageId,
            IpPoolId = pool.Id,
        };
        IpamCreationIntent intent = await coordinator.PrepareAsync(node.Name, request, "queued-creation", admin, "creation-reserve");
        await ipam.AttachOperationAsync(intent.Id, "queued-operation", admin, "creation-operation");
        IpamCreationIntent queued = (await ipam.GetIntentAsync(intent.Id))!;
        IpamBinding binding = await ipam.BindingAsync(queued.BindingId!, admin);
        Assert(queued.State == "reserved" && queued.Revision > 1, "An attached queue operation increments the revision without proving dispatch.");

        IpamCreationIntent observed = await coordinator.ReconcileAsync(queued.Id, admin);
        IpamBinding observedBinding = await ipam.BindingAsync(queued.BindingId!, admin);
        Assert(observed.State == "reserved" && observed.Revision == queued.Revision && observed.UpdatedAt == queued.UpdatedAt, "Observation-only reconcile must preserve the reserved intent without a compensating state write.");
        Assert(observedBinding.State == "reserved" && observedBinding.Revision == binding.Revision && (await ipam.PoolAsync(pool.Id, admin)).AvailableAddresses == 1, "Reconcile must neither quarantine nor release the reserved binding and address.");
        Assert(factory.Calls == 0 && invoker.EvidenceCalls == 0 && invoker.CreateCalls == 0, "An undispatched reservation has no agent receipt to reconcile and must not issue any RPC.");

        VirtualMachineResponse created = await coordinator.ExecuteAsync(queued.Id);
        IpamCreationIntent bound = (await ipam.GetIntentAsync(queued.Id))!;
        Assert(created.Uuid == queued.PlannedUuid && bound.State == "bound" && invoker.CreateCalls == 1, "The queued initial execution must still win dispatch and bind the exact reserved creation after reconcile.");
        await ExpectConflictAsync(() => coordinator.ExecuteAsync(queued.Id));
        Assert(invoker.CreateCalls == 1, "Reconciliation must not authorize replay of an already dispatched creation.");

        IpamCreationIntent missing = await coordinator.PrepareAsync(node.Name, request with { Name = "missing-receipt-vm" }, "missing-receipt", admin, "missing-receipt-reserve");
        Assert(await ipam.MarkDispatchedAsync(missing.Id), "The missing-receipt scenario must cross the durable dispatch boundary first.");
        int evidenceCalls = invoker.EvidenceCalls;
        IpamCreationIntent quarantined = await coordinator.ReconcileAsync(missing.Id, admin);
        Assert(quarantined.State == "quarantined" && invoker.EvidenceCalls == evidenceCalls + 1, "NotFound for a genuinely dispatched creation must still quarantine ambiguous work.");
        Assert((await ipam.BindingAsync(missing.BindingId!, admin)).State == "quarantined" && (await ipam.PoolAsync(pool.Id, admin)).AvailableAddresses == 0, "Missing receipts must never free the reserved address.");
        IpamCreationIntent repeated = await coordinator.ReconcileAsync(missing.Id, admin);
        Assert(repeated.State == "quarantined" && repeated.Revision == quarantined.Revision, "Repeated NotFound must retain quarantine without replay or release.");
        await ExpectConflictAsync(() => coordinator.ExecuteAsync(missing.Id));
        Assert(invoker.CreateCalls == 1, "Ambiguous work must never be automatically executed again.");
    }

    private static async Task ExpectConflictAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ResourceException exception) when (exception.StatusCode == 409)
        {
            return;
        }

        throw new InvalidOperationException("Expected a durable creation conflict.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FixtureFactory(NodeResource node, string agent, FixtureInvoker invoker) : IClusterClientFactory
    {
        public int Calls { get; private set; }

        public bool TryCreate(string name, out ClusterAgent.ClusterAgentClient? client)
        {
            throw new InvalidOperationException("Creation must use the identity-bound client factory overload.");
        }

        public bool TryCreate(string name, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? client)
        {
            Assert(name == node.Name && expectedNodeId == node.Id && expectedAgentId == agent, "Every RPC client must remain bound to the original node and agent.");
            Calls++;
            client = new ClusterAgent.ClusterAgentClient(invoker);
            return true;
        }
    }

    private sealed class FixtureInvoker(string agent) : CallInvoker
    {
        private RpcCreateRequest? _creation;

        public int CreateCalls { get; private set; }

        public int EvidenceCalls { get; private set; }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            object response;
            switch (method.Name)
            {
                case "GetAgentCapabilities":
                    response = new AgentCapabilitiesReply { AgentId = agent, ProtocolVersion = 1, ProvisioningReceipts = true, ExpectedUuidDelete = true };
                    break;
                case "CreateVirtualMachine":
                    CreateCalls++;
                    _creation = ((RpcCreateRequest)(object)request).Clone();
                    response = new VirtualMachineReply { VirtualMachine = new VirtualMachine { Name = _creation.Name, Uuid = _creation.PlannedUuid, Persistent = true } };
                    break;
                case "GetProvisioningEvidence":
                    EvidenceCalls++;
                    ProvisioningReceiptRequest receipt = (ProvisioningReceiptRequest)(object)request;
                    if (_creation is null || receipt.CreationId != _creation.CreationId)
                    {
                        throw new RpcException(new Status(StatusCode.NotFound, "No receipt exists for this creation."));
                    }

                    Assert(receipt.ExpectedAgentId == agent, "Evidence must come from the fixed agent.");
                    response = new ProvisioningEvidenceReply
                    {
                        Receipt = new ProvisioningReceiptReply
                        {
                            CreationId = _creation.CreationId,
                            Uuid = _creation.PlannedUuid,
                            Name = _creation.Name,
                            RequestFingerprint = _creation.RequestFingerprint,
                            AgentId = agent,
                            State = "Created",
                            Attempt = 1,
                        },
                        VirtualMachine = new VirtualMachine { Name = _creation.Name, Uuid = _creation.PlannedUuid, Persistent = true },
                        ManagedDomainVerified = true,
                        CreationMarkerVerified = true,
                        Mac = _creation.MacAddress,
                        Bridge = _creation.BridgeName,
                        Address = _creation.CloudInit.Ipv4Address.Split('/')[0],
                    };
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected creation fixture RPC: {method.Name}");
            }

            return new AsyncUnaryCall<TResponse>(Task.FromResult((TResponse)response), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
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

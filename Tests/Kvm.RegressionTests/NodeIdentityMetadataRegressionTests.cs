using Control.Controllers;
using Control.Data.Context;
using Control.Interface;
using Control.Middlewares;
using Control.Model.Options;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Reflection;

public static class NodeIdentityMetadataRegressionTests
{
    private const string _password = "Metadata-regression-password-91ef";
    private const string _bearerToken = "metadata-fixture-bearer-token";
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _otherUuid = "22222222-2222-4222-8222-222222222222";
    private const string _agentId = "33333333-3333-4333-8333-333333333333";
    private static readonly AdminActor _administrator = new("admin-id", "root", "Administrator", "administrator", true, []);

    public static async Task RunNodeIdentityMetadataRegressionTestsAsync()
    {
        await VerifyValidationAndPolicyAsync();
        await DatabaseFixture.RunAsync("node identity and VM metadata", RunDatabaseAsync, control: true);
    }

    private static async Task VerifyValidationAndPolicyAsync()
    {
        MethodInfo action = typeof(VirtualMachineMetadataController).GetMethod(nameof(VirtualMachineMetadataController.Save))!;
        Assert(await AdminEndpointPermissionsRegressionTests.GetPermissionAsync<VirtualMachineMetadataController>(nameof(VirtualMachineMetadataController.Save)) == "vm.metadata.write" && action.GetCustomAttribute<ManagementMetadataOnlyAttribute>() is not null, "Metadata must have its dedicated permission and explicit maintenance exemption.");
        NodeConnection oldConstructor = new("node-a", "https://127.0.0.1:1", false, "fixture");
        Assert(oldConstructor.Id is null && oldConstructor.AgentId is null, "Legacy node connection constructors must remain valid without inventing immutable identities.");
        ControlDatabase unavailable = new("Server=127.0.0.1;Port=1;User ID=unused;Database=unused;Connection Timeout=1;SslMode=None");
        ResourceStore store = new(unavailable, new EphemeralDataProtectionProvider(), Options.Create(new ClustersOptions()));
        string id = Guid.NewGuid().ToString("N");
        VirtualMachineMetadataInput input = new(id, _uuid, 0, "Display", "Notes");
        AdminActor operatorActor = new("operator", "operator", "Operator", "operator", true, []);
        await ExpectResourceAsync(() => store.BindAgentAsync(id, 1, _agentId, operatorActor, "denied-bind", default), 403);
        await ExpectResourceAsync(() => store.BindAgentAsync(id, 1, Guid.NewGuid().ToString("N"), _administrator, "invalid-agent", default), 400);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { NodeId = Guid.NewGuid().ToString("N") }, _administrator, "wrong-node", default), 409);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { Uuid = _otherUuid }, _administrator, "wrong-vm", default), 409);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { DisplayName = new string('n', 101) }, _administrator, "long-display", default), 400);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { DisplayName = "newline\n" }, _administrator, "display-control", default), 400);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { Notes = new string('n', 1001) }, _administrator, "long-notes", default), 400);
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(id, "node-a", _uuid, input with { Notes = "secret\0" }, _administrator, "notes-control", default), 400);
        await ExpectResourceAsync(() => store.ReadVmMetadataAsync(id, ["not-a-uuid"], default), 400);
        Assert((await store.ReadVmMetadataAsync(id, [], default)).Count == 0, "Empty VM batches must not open the database.");
        FixtureFactory factory = new(new FixtureInvoker());
        VirtualMachineMetadataController controller = new(new VirtualMachineMetadataService(store, factory));
        Assert(await controller.Save("node-a", "vm", null, default) is JsonResult { StatusCode: 400 } && factory.CreateCalls == 0, "Missing metadata identity must be rejected before database or RPC resolution.");
        DefaultHttpContext http = await AuthenticateAsync(new FixtureRegistry(oldConstructor with { Maintenance = true }), includeMetadataMarker: true);
        Assert(http.Response.StatusCode == 200 && AdminIdentity.Get(http) is not null, "Explicit metadata-only mutations must remain available during maintenance.");
        DefaultHttpContext blocked = await AuthenticateAsync(new FixtureRegistry(oldConstructor with { Maintenance = true }), includeMetadataMarker: false);
        Assert(blocked.Response.StatusCode == 409, "Ordinary host mutations must remain blocked during maintenance.");
        Console.WriteLine("PASS node identity/metadata: compatibility, explicit permission/maintenance policy, canonical IDs and bounded/control-safe input validation");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ControlDatabase sql = fixture.Control;
        AccessStore access = new(sql, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminActor root = (await access.LoginAsync("root", _password, "metadata-root") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        await new AuditWriter(sql).InitializeAsync();
        EphemeralDataProtectionProvider protection = new();
        ResourceStore store = new(sql, protection, Options.Create(new ClustersOptions()));
        await store.InitializeAsync();
        await store.InitializeAsync();
        ControlDatabase secondSql = new(fixture.ConnectionString);
        ResourceStore other = new(secondSql, protection, Options.Create(new ClustersOptions()));
        await other.InitializeAsync();
        NodeResource node = await store.SaveNodeAsync(null, new NodeInput("metadata-node", "Metadata node", "https://127.0.0.1:1", null, null, true, true, false, "not-in-audit-fixture-token"), root, "node-create", default);
        Assert(node.AgentId is null && (await store.GetNodeIdentityAsync("METADATA-NODE")).Id == node.Id, "Only an authoritative database row may supply the immutable node ID; new nodes have no agent trust.");
        NodeConnection before = await store.ConnectionByIdAsync(node.Id);
        Assert(before.Id == node.Id && before.AgentId is null && (await store.ConnectionsAsync()).Single().Id == node.Id, "Both connection projections must include the immutable ID without auto-binding an agent.");
        node = await VerifyBindingsAsync(store, other, sql, node, root);
        await VerifyMetadataAsync(store, other, sql, node, root);
        await VerifyControllerAsync(store, node, root);
        await VerifyAuditRollbackAsync(store, sql, node, root);
        await VerifyNodeReplacementAsync(store, sql, node, root);
        Console.WriteLine($"PASS node identity/metadata MySQL: restart-safe v2, explicit agent binding, concurrency, batch metadata, UUID/node replacement, read-only controller and atomic audit");
    }

    private static async Task<NodeResource> VerifyBindingsAsync(ResourceStore store, ResourceStore other, ControlDatabase sql, NodeResource node, AdminActor root)
    {
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] writers = Enumerable.Range(0, 8).Select(async index =>
        {
            await start.Task;
            try
            {
                await (index % 2 == 0 ? store : other).BindAgentAsync(node.Id, node.Revision, _agentId, root, $"bind-{index}", default);
                return true;
            }
            catch (ResourceException exception) when (exception.StatusCode == 409)
            {
                return false;
            }
        }).ToArray();
        start.SetResult();
        Assert((await Task.WhenAll(writers)).Count(value => value) == 1, "Concurrent first agent confirmations must have one revision winner.");
        node = await store.GetNodeIdentityAsync(node.Name);
        Assert(node.AgentId == _agentId && node.Revision == 2, "Confirmed binding must persist and advance the node revision once.");
        Assert((await other.ConnectionByIdAsync(node.Id)).AgentId == _agentId, "A second store must observe the explicitly bound agent.");
        using NodeRegistry registry = new(store, NullLogger<NodeRegistry>.Instance);
        await registry.RefreshAsync();
        Assert(registry.TryGetNode(node.Name, out NodeConnection? connection) && connection?.Id == node.Id && connection.AgentId == _agentId, "The immutable registry snapshot must publish node and agent identity together.");
        await ExpectResourceAsync(() => store.BindAgentAsync(node.Id, 1, _otherUuid, root, "stale-rebind", default), 409);
        await ExpectResourceAsync(() => store.BindAgentAsync(node.Id, node.Revision, _otherUuid, root, "unsupported-rebind", default), 409);
        node = await store.SaveNodeAsync(node.Id, new NodeInput(null, "Edited metadata node", node.Address, null, null, true, true, false, null, node.Revision), root, "node-update", default);
        Assert(node.AgentId == _agentId && (await store.GetNodeIdentityAsync(node.Name)).AgentId == _agentId, "Editing the node endpoint or label must preserve, not silently rediscover, the bound agent identity.");
        Assert(await CountAsync(sql, "SELECT COUNT(*) FROM audit_events WHERE action='node.agent.bind'") == 1, "Only the winning agent confirmation may be audited.");
        return node;
    }

    private static async Task VerifyMetadataAsync(ResourceStore store, ResourceStore other, ControlDatabase sql, NodeResource node, AdminActor root)
    {
        Assert((await store.ReadVmMetadataAsync(node.Id, [_uuid])).Count == 0, "A missing UUID has no metadata row or invented revision.");
        VirtualMachineMetadataInput input = new(node.Id, _uuid, 0, " Display name ", "Line one\r\nLine two\tvalue");
        VirtualMachineMetadata saved = await store.SaveVmMetadataAsync(node.Id, node.Name, _uuid, input, root, "metadata-create", default);
        Assert(saved == new VirtualMachineMetadata("Display name", "Line one\nLine two\tvalue", 1), "First metadata saves must normalize text/newlines and start revision one.");
        Assert((await other.ReadVmMetadataAsync(node.Id, [_uuid, _otherUuid]))[_uuid] == saved, "A second store must batch-read committed metadata by exact UUID.");
        await ExpectResourceAsync(() => other.SaveVmMetadataAsync(node.Id, node.Name, _uuid, input, root, "stale-create", default), 409);
        VirtualMachineMetadata cleared = await store.SaveVmMetadataAsync(node.Id, node.Name, _uuid, input with { Revision = 1, DisplayName = null, Notes = null }, root, "metadata-clear", default);
        Assert(cleared is { DisplayName: "", Notes: "", Revision: 2 } && (await store.ReadVmMetadataAsync(node.Id, [_uuid]))[_uuid] == cleared, "Clearing must preserve a revisioned row and cannot restore the revision-zero state.");
        await ExpectResourceAsync(() => other.SaveVmMetadataAsync(node.Id, node.Name, _uuid, input, root, "stale-after-clear", default), 409);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] writers = Enumerable.Range(0, 8).Select(async index =>
        {
            await start.Task;
            try
            {
                await (index % 2 == 0 ? store : other).SaveVmMetadataAsync(node.Id, node.Name, _otherUuid, input with { Uuid = _otherUuid, DisplayName = $"Writer {index}" }, root, $"metadata-race-{index}", default);
                return true;
            }
            catch (ResourceException exception) when (exception.StatusCode == 409)
            {
                return false;
            }
        }).ToArray();
        start.SetResult();
        Assert((await Task.WhenAll(writers)).Count(value => value) == 1, "Concurrent revision-zero creates across stores must have exactly one winner.");
        List<string> batch = [_uuid, _otherUuid];
        batch.AddRange(Enumerable.Range(0, 1030).Select(_ => Guid.NewGuid().ToString("D")));
        Assert((await store.ReadVmMetadataAsync(node.Id, batch)).Count == 2, "Large VM inventory reads must return only saved UUIDs across bounded batches.");
        Assert(await CountAsync(sql, "SELECT COUNT(*) FROM kvm_vm_metadata") == 2, "Unknown VM identities must never inherit same-name metadata.");
    }

    private static async Task VerifyControllerAsync(ResourceStore store, NodeResource node, AdminActor root)
    {
        FixtureInvoker invoker = new();
        FixtureFactory factory = new(invoker);
        DefaultHttpContext http = await AuthenticateAsync(new FixtureRegistry(await store.ConnectionByIdAsync(node.Id)), includeMetadataMarker: true, root);
        VirtualMachineMetadataController controller = new(new VirtualMachineMetadataService(store, factory)) { ControllerContext = new ControllerContext { HttpContext = http } };
        VirtualMachineMetadataInput input = new(node.Id, _uuid, 2, "Controller label", "No host changes");
        Assert(await controller.Save(node.Name, "technical-name", input with { NodeId = Guid.NewGuid().ToString("N") }, default) is JsonResult { StatusCode: 409 } && invoker.ReadCalls == 0, "A replaced directory identity must conflict before making any VM read.");
        invoker.Uuid = _otherUuid;
        Assert(await controller.Save(node.Name, "technical-name", input, default) is JsonResult { StatusCode: 409 }, "A same-name VM replacement must conflict rather than changing the old UUID's metadata.");
        Assert((await store.ReadVmMetadataAsync(node.Id, [_uuid]))[_uuid].Revision == 2, "A UUID mismatch must not persist metadata.");
        invoker.Uuid = _uuid;
        IActionResult result = await controller.Save(node.Name, "technical-name", input, default);
        Assert(result is JsonResult { StatusCode: 200, Value: Response<VirtualMachineMetadata> { Data.Revision: 3 } }, "Metadata writes must succeed in maintenance for the verified managed UUID.");
        Assert(factory.ExpectedNodeId == node.Id && factory.ExpectedAgentId == node.AgentId && invoker.Methods.All(method => method == "GetVirtualMachine"), "Metadata must pin the directory identity and call no host mutation RPC.");
        invoker.Failure = StatusCode.Internal;
        Assert(await controller.Save(node.Name, "technical-name", input, default) is JsonResult { StatusCode: 502 }, "RPC failures must be returned through the sanitized host boundary.");
    }

    private static async Task VerifyAuditRollbackAsync(ResourceStore store, ControlDatabase sql, NodeResource node, AdminActor root)
    {
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "metadata_audit_suspended");
        try
        {
            await ExpectExceptionAsync<DbException>(() => store.SaveVmMetadataAsync(node.Id, node.Name, _uuid, new(node.Id, _uuid, 3, "Must rollback", null), root, "metadata-audit-rollback", default));
            await ExpectExceptionAsync<DbException>(() => store.BindAgentAsync(node.Id, node.Revision, _agentId, root, "binding-audit-rollback", default));
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "metadata_audit_suspended", "audit_events");
        }

        Assert((await store.ReadVmMetadataAsync(node.Id, [_uuid]))[_uuid] is { DisplayName: "Controller label", Revision: 3 }, "Audit failure must roll back metadata and revision together.");
        Assert((await store.GetNodeIdentityAsync(node.Name)) is { AgentId: _agentId } unchanged && unchanged.Revision == node.Revision, "Audit failure must roll back a replacement agent binding and node revision.");
    }

    private static async Task VerifyNodeReplacementAsync(ResourceStore store, ControlDatabase sql, NodeResource node, AdminActor root)
    {
        await store.DeleteAsync("nodes", node.Id, node.Revision, root, "delete-directory-only", default);
        Assert(await CountAsync(sql, "SELECT COUNT(*) FROM kvm_vm_metadata") == 0 && await CountAsync(sql, "SELECT COUNT(*) FROM kvm_node_agents") == 0, "Directory deletion may cascade metadata and binding rows only.");
        NodeResource replacement = await store.SaveNodeAsync(null, new NodeInput(node.Name, "Replacement", node.Address, null, null, true, false, false, "replacement-fixture-token"), root, "replace-directory", default);
        Assert(replacement.Id != node.Id && replacement.AgentId is null && (await store.ReadVmMetadataAsync(replacement.Id, [_uuid])).Count == 0, "Same-name node recreation must get a new directory ID and inherit no metadata or agent trust.");
        await ExpectResourceAsync(() => store.SaveVmMetadataAsync(node.Id, node.Name, _uuid, new(node.Id, _uuid, 3, "Old draft", null), root, "old-node-draft", default), 409);
        FixtureInvoker invoker = new()
        {
            BeforeReply = async () =>
            {
                await store.DeleteAsync("nodes", replacement.Id, replacement.Revision, root, "delete-during-read", default);
                await store.SaveNodeAsync(null, new NodeInput(node.Name, "Later replacement", node.Address, null, null, true, false, false, "later-fixture-token"), root, "replace-during-read", default);
            },
        };
        DefaultHttpContext http = await AuthenticateAsync(new FixtureRegistry(await store.ConnectionByIdAsync(replacement.Id)), includeMetadataMarker: true, root);
        VirtualMachineMetadataController controller = new(new VirtualMachineMetadataService(store, new FixtureFactory(invoker))) { ControllerContext = new ControllerContext { HttpContext = http } };
        await ExpectResourceAsync(() => controller.Save(node.Name, "technical-name", new(replacement.Id, _uuid, 0, "Stale after RPC", null), default), 409);
        Assert(await CountAsync(sql, "SELECT COUNT(*) FROM kvm_vm_metadata") == 0, "The post-RPC SQL recheck must reject same-name node recreation without a stray metadata row.");
    }

    private static async Task<DefaultHttpContext> AuthenticateAsync(INodeRegistry registry, bool includeMetadataMarker, AdminActor? actor = null)
    {
        DefaultHttpContext http = new();
        http.Request.Method = "PUT";
        http.Request.Path = "/api/v1/admin/clusters/metadata-node/vms/technical-name/metadata";
        http.Request.RouteValues["node"] = registry.GetNodes().Single().Name;
        http.Request.Headers.Authorization = $"Bearer {_bearerToken}";
        http.Response.Body = new MemoryStream();
        List<object> metadata = [new AdminPermissionAttribute("vm.metadata.write")];
        if (includeMetadataMarker)
        {
            metadata.Add(new ManagementMetadataOnlyAttribute());
        }

        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "metadata fixture"));
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAdminSessionAuthenticator>(new StaticAuthenticator(actor ?? _administrator))
            .AddSingleton(registry)
            .AddAuthentication(options =>
            {
                options.DefaultScheme = AdminAuthenticationDefaults.Scheme;
                options.DefaultAuthenticateScheme = AdminAuthenticationDefaults.Scheme;
                options.DefaultChallengeScheme = AdminAuthenticationDefaults.Scheme;
                options.DefaultForbidScheme = AdminAuthenticationDefaults.Scheme;
            })
            .AddScheme<AuthenticationSchemeOptions, AdminBearerAuthenticationHandler>(AdminAuthenticationDefaults.Scheme, _ => { })
            .Services
            .AddSingleton<IAuthorizationPolicyProvider, AdminAuthorizationPolicyProvider>()
            .AddSingleton<IAuthorizationHandler, AdminPermissionAuthorizationHandler>()
            .AddAuthorization()
            .BuildServiceProvider();

        ApplicationBuilder builder = new(services);
        builder.Use(async (ctx, nextMiddleware) =>
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            ctx.RequestServices = scope.ServiceProvider;
            await nextMiddleware(ctx);
        });
        builder.UseAuthentication();
        builder.UseAuthorization();
        builder.UseMiddleware<AdminRequestGuardMiddleware>();
        builder.Run(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        await builder.Build()(http);
        return http;
    }

    private sealed class StaticAuthenticator(AdminActor actor) : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AdminSessionAuthentication?>(token == _bearerToken ? new(actor, DateTimeOffset.UtcNow.AddHours(1), "hash") : null);
        }
    }

    private static async Task<long> CountAsync(ControlDatabase database, string sql)
    {
        await using DbConnection connection = await TestSql.OpenAsync(database);
        await using DbCommand command = TestSql.Command(connection, null, sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExpectResourceAsync(Func<Task> action, int status)
    {
        try
        {
            await action();
        }
        catch (ResourceException exception) when (exception.StatusCode == status)
        {
            return;
        }

        throw new InvalidOperationException($"Expected ResourceException HTTP {status}.");
    }

    private static async Task ExpectExceptionAsync<T>(Func<Task> action)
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
        catch (Exception exception) when (typeof(T) == typeof(DbException) && TestSql.ContainsDatabaseException(exception))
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

    private sealed class FixtureRegistry(NodeConnection connection) : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [connection];
        }

        public bool TryGetNode(string name, out NodeConnection? node)
        {
            node = string.Equals(name, connection.Name, StringComparison.OrdinalIgnoreCase) ? connection : null;
            return node is not null;
        }
    }

    private sealed class FixtureFactory(FixtureInvoker invoker) : IClusterClientFactory
    {
        public int CreateCalls { get; private set; }

        public string? ExpectedNodeId { get; private set; }

        public string? ExpectedAgentId { get; private set; }

        public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? client)
        {
            throw new InvalidOperationException("Metadata must use the identity-pinned factory overload.");
        }

        public bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? client)
        {
            CreateCalls++;
            ExpectedNodeId = expectedNodeId;
            ExpectedAgentId = expectedAgentId;
            client = new ClusterAgent.ClusterAgentClient(invoker);
            return true;
        }
    }

    private sealed class FixtureInvoker : CallInvoker
    {
        public string Uuid { get; set; } = _uuid;

        public int ReadCalls { get; private set; }

        public List<string> Methods { get; } = [];

        public StatusCode? Failure { get; set; }

        public Func<Task>? BeforeReply { get; init; }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            Assert(method.Name == "GetVirtualMachine", "Metadata controller attempted an unexpected host mutation RPC.");
            ReadCalls++;
            Methods.Add(method.Name);
            return new AsyncUnaryCall<TResponse>(ReplyAsync<TResponse>(), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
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

        private async Task<T> ReplyAsync<T>()
        {
            if (Failure is { } failure)
            {
                throw new RpcException(new Status(failure, "sensitive-fixture-host-detail"));
            }

            if (BeforeReply is not null)
            {
                await BeforeReply();
            }

            return (T)(object)new VirtualMachineReply { VirtualMachine = new VirtualMachine { Name = "technical-name", Uuid = Uuid, ConfigOnly = true } };
        }
    }
}

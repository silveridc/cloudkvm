using Control.Controllers;
using Control.Data.Context;
using Control.Interface;
using Control.Middlewares;
using Control.Model;
using Control.Model.Options;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Reflection;

public static class AdoptionControlRegressionTests
{
    private const string _password = "Adoption-regression-password-83d1";
    private const string _bearerToken = "adoption-regression-bearer-token";
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _fingerprint = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string _storageFingerprint = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    public static async Task RunAdoptionControlRegressionTestsAsync()
    {
        VerifyPermissions();
        await VerifyControllerAsync();
        await DatabaseFixture.RunAsync("adoption permission", VerifyExecutionPermissionAsync, control: true);
    }

    private static void VerifyPermissions()
    {
        foreach (string role in new[] { "reader", "operator", "administrator" })
        {
            AdminActor actor = new("actor", "actor", "Actor", role, true, []);
            Assert(actor.Can("vm.adopt", "node-a") == (role == "administrator"), "Adoption must be administrator-only, independently of all-node scope.");
        }

        foreach (string method in new[] { nameof(ClustersController.ListAdoptionCandidates), nameof(ClustersController.GetAdoptionPreview), nameof(ClustersController.AdoptExistingVirtualMachine) })
        {
            MethodInfo action = typeof(ClustersController).GetMethod(method)!;
            Assert(action.GetCustomAttributes<AdminPermissionAttribute>().Single().Permission == "vm.adopt", "Every discovery, preview and adoption action must require the dedicated permission.");
        }

        Console.WriteLine("PASS adoption Control: dedicated administrator-only discovery, preview and mutation permissions");
    }

    private static async Task VerifyControllerAsync()
    {
        FixtureInvoker invoker = new();
        FixtureFactory factory = new(invoker);
        IOptions<CacheOptions> cacheOptions = Options.Create(new CacheOptions { InstanceName = $"AdoptionControl-{Guid.NewGuid():N}" });
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationQueue queue = new(new OperationCache(memory, cacheOptions, new ControlInstance()), Options.Create(new OperationOptions()));
        ClusterManagementService service = new(factory, queue, new OperationSubmissionService(queue), new VncConsoleTicketStore(memory, cacheOptions), new MetricsStore(), new FixtureRegistry(), new FixedOptionsMonitor<ClusterMetricsOptions>(new ClusterMetricsOptions()));
        ClustersController controller = new(service);
        DefaultHttpContext http = new();
        http.Request.Method = "POST";
        http.Request.Path = "/api/v1/admin/clusters/node-a/vms/existing/adoption";
        http.Request.RouteValues["node"] = "node-a";
        http.Request.RouteValues["name"] = "existing";
        http.Request.Headers.Authorization = $"Bearer {_bearerToken}";
        http.Response.Body = new MemoryStream();
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AdminPermissionAttribute("vm.adopt")), "adoption regression"));
        AdminActor adminActor = new("admin-id", "root", "Root", "administrator", true, []);
        await AuthenticatePipelineAsync(http, adminActor, new FixtureRegistry());
        Assert(http.Response.StatusCode == 200 && AdminIdentity.Get(http)?.Can("vm.adopt", "node-a") == true, "Administrator Bearer session must retain adoption permission.");
        controller.ControllerContext = new ControllerContext { HttpContext = http, RouteData = new Microsoft.AspNetCore.Routing.RouteData() };
        controller.RouteData.Values["node"] = "node-a";
        controller.RouteData.Values["name"] = "existing";

        VirtualMachineAdoptionCandidatesResponse disabled = Data<VirtualMachineAdoptionCandidatesResponse>(await controller.ListAdoptionCandidates("node-a", default));
        Assert(!disabled.Enabled && disabled.Candidates.Count == 0, "Disabled node adoption must remain disabled without invented candidates.");
        invoker.Enabled = true;
        VirtualMachineAdoptionCandidatesResponse candidates = Data<VirtualMachineAdoptionCandidatesResponse>(await controller.ListAdoptionCandidates("node-a", default));
        Assert(candidates.Enabled && candidates.Candidates.Single() is { Name: "existing", Uuid: _uuid, Persistent: true, Eligible: true }, "Discovery maps safe domain identity and eligibility.");
        VirtualMachineAdoptionPreviewResponse preview = Data<VirtualMachineAdoptionPreviewResponse>(await controller.GetAdoptionPreview("node-a", "existing", default));
        Assert(preview.ConfigurationFingerprint == _fingerprint && preview.PersistentMemoryMiB == 8192 && preview.PersistentVirtualCpuCount == 4, "Preview preserves the current configuration fingerprint and MiB/CPU values.");
        invoker.Failure = Grpc.Core.StatusCode.FailedPrecondition;
        Assert(await controller.GetAdoptionPreview("node-a", "existing", default) is JsonResult { StatusCode: 409 }, "Stale or denied preview preconditions return HTTP 409.");
        invoker.Failure = Grpc.Core.StatusCode.Unimplemented;
        Assert(await controller.ListAdoptionCandidates("node-a", default) is JsonResult { StatusCode: 501 }, "Older agents are explicitly unsupported, not treated as enabled.");
        invoker.Failure = null;

        foreach (AdoptExistingVirtualMachineRequest? invalid in new AdoptExistingVirtualMachineRequest?[] { null, new(null, _fingerprint), new(Guid.Empty.ToString("D"), _fingerprint), new(_uuid, "short"), new(_uuid, new string('g', 64)) })
        {
            Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", invalid, default) is JsonResult { StatusCode: 400 }, "Missing or invalid preview identities must be rejected before enqueue.");
        }

        AdoptExistingVirtualMachineRequest request = new(_uuid, _fingerprint);
        Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", request, default) is JsonResult { StatusCode: 400 }, "Adoption requires an idempotency key.");
        http.Request.Headers["Idempotency-Key"] = "same-adoption-intent";
        OperationResponse first = Data<OperationResponse>(await controller.AdoptExistingVirtualMachine("node-a", "existing", request, default), 202);
        OperationResponse duplicate = Data<OperationResponse>(await controller.AdoptExistingVirtualMachine("node-a", "existing", request, default), 202);
        Assert(first.Id == duplicate.Id && first.Type == "vm.adopt" && first.Status == OperationStatus.Queued && invoker.AdoptionCalls == 0, "Repeated acceptance reuses the same queued operation without executing RPC on the request path.");
        Assert(http.Response.Headers.Location == $"/api/v1/admin/clusters/node-a/operations/{first.Id}", "Accepted adoption includes its node-scoped operation Location.");
        Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", request with { ConfigurationFingerprint = new string('b', 64) }, default) is JsonResult { StatusCode: 409 }, "Reusing an intent key with a different preview conflicts.");
        await using IAsyncEnumerator<OperationWorkItem> work = queue.ReadAllAsync(default).GetAsyncEnumerator();
        Assert(await work.MoveNextAsync(), "Accepted adoption must have exactly one local work item.");
        OperationWorkItem item = work.Current;
        Assert(item.Operation.Actor?.Id == "admin-id" && item.Operation.Type == "vm.adopt", "The queue retains immutable administrator metadata.");
        VirtualMachineResponse result = (VirtualMachineResponse)(await item.Work(default))!;
        queue.ReleaseQueueSlot();
        Assert(result.ConfigOnly && invoker.AdoptionCalls == 1 && invoker.LastAdoption is { Name: "existing", Uuid: _uuid, ConfigurationFingerprint: _fingerprint }, "Queued RPC uses the selected VM UUID and fingerprint and returns config-only ownership.");
        VirtualMachineConfigResponse configuration = Data<VirtualMachineConfigResponse>(await controller.GetVirtualMachineConfig("node-a", "existing", default));
        Assert(configuration.ConfigOnly && configuration.SystemDisk is null, "Config-only HTTP configuration exposes no managed disk or host path.");

        AdoptExistingVirtualMachineRequest fullRequest = new(_uuid, _fingerprint, Full: true, StorageFingerprint: _storageFingerprint.ToUpperInvariant());
        Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", fullRequest with { StorageFingerprint = null }, default) is JsonResult { StatusCode: 400 }, "Full adoption requires a storage fingerprint in addition to the configuration fingerprint.");
        Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", fullRequest with { StorageFingerprint = new string('z', 64) }, default) is JsonResult { StatusCode: 400 }, "A non-hexadecimal storage fingerprint is rejected before enqueue.");
        Assert(await controller.AdoptExistingVirtualMachine("node-a", "existing", fullRequest, default) is JsonResult { StatusCode: 409 }, "A configuration-only intent cannot be silently promoted to full adoption.");

        invoker.FullEligible = true;
        VirtualMachineAdoptionPreviewResponse fullPreview = Data<VirtualMachineAdoptionPreviewResponse>(await controller.GetAdoptionPreview("node-a", "existing", default));
        Assert(fullPreview.FullEligible && fullPreview.StorageFingerprint == _storageFingerprint && fullPreview.Candidate.ConfigOnly, "The full preview exposes the storage fingerprint and identifies an existing configuration-only guest.");
        IReadOnlyList<VirtualMachineAdoptionStorageResponse> resources = fullPreview.Storage!;
        Assert(resources is [{ Target: "sda", File: "existing.qcow2", Kind: "disk", Managed: true, CanResize: true }, { File: "base.qcow2", Managed: false, CanResize: false }], "The preview distinguishes managed resources from retained backing files without host paths.");
        http.Request.Headers["Idempotency-Key"] = "explicit-full-adoption-intent";
        OperationResponse fullAccepted = Data<OperationResponse>(await controller.AdoptExistingVirtualMachine("node-a", "existing", fullRequest, default), 202);
        OperationResponse fullRetry = Data<OperationResponse>(await controller.AdoptExistingVirtualMachine("node-a", "existing", fullRequest with { StorageFingerprint = _storageFingerprint }, default), 202);
        Assert(fullAccepted.Id == fullRetry.Id && fullAccepted.Id != first.Id, "Canonical storage fingerprints deduplicate only the same full adoption intent.");
        Assert(await work.MoveNextAsync(), "Full adoption must enqueue one operation separately from configuration-only adoption.");
        VirtualMachineResponse full = (VirtualMachineResponse)(await work.Current.Work(default))!;
        queue.ReleaseQueueSlot();
        Assert(full.FullAdopted && !full.ConfigOnly && invoker.AdoptionCalls == 2 && invoker.LastAdoption is { Full: true, StorageFingerprint: _storageFingerprint }, "The queued full RPC carries both fingerprints and returns the full management mode.");
        VirtualMachineConfigResponse fullConfig = Data<VirtualMachineConfigResponse>(await controller.GetVirtualMachineConfig("node-a", "existing", default));
        Assert(fullConfig.FullAdopted && fullConfig.SystemDisk is { Adopted: true, Target: "sda", CanResize: false, ResizeReason: "Disk has a dependent image." }, "An adopted disk can explicitly disallow resizing without breaking the VM configuration response.");
        VirtualMachineSystemDiskResponse grown = Data<VirtualMachineSystemDiskResponse>(await controller.ResizeVirtualMachineDisk("node-a", "existing", new(24), default));
        Assert(grown is { Adopted: true, Target: "sda", CanResize: true, SizeGiB: 24 }, "Resize returns the adopted disk target and capability without changing legacy disk response semantics.");
        Console.WriteLine("PASS adoption Control: mode-specific confirmation, fingerprint/idempotency binding, safe storage preview, full/configuration-only mapping and disk capabilities");
    }

    private static async Task VerifyExecutionPermissionAsync(DatabaseFixture fixture)
    {
        ControlDatabase database = fixture.Control;
        AccessStore access = new(database, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminActor root = (await access.LoginAsync("root", _password, "adoption-root") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        AdminUserResponse user = await access.CreateUserAsync(new("adoption-admin", "Adoption administrator", _password, "administrator", true, true, []), root, "create");
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationQueue queue = new(new OperationCache(memory, Options.Create(new CacheOptions { InstanceName = $"AdoptionAcl-{Guid.NewGuid():N}" }), new ControlInstance()), Options.Create(new OperationOptions()), accessStore: access);
        OperationActorMetadata actor = new(user.Id, user.UserName, user.DisplayName, "administrator");
        ControlOperation operation = new("test", "intent", "hash", "vm.adopt", "node-a", "owner", actor: actor);
        await queue.PrepareExecutionAsync(operation);
        await access.UpdateUserAsync(user.Id, new(user.Revision, user.DisplayName, null, "operator", true, true, []), root, "downgrade");
        try
        {
            await queue.PrepareExecutionAsync(operation);
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.PermissionDenied)
        {
            Console.WriteLine($"PASS adoption MySQL: queued adoption revalidates the dedicated permission after an administrator becomes an operator");
            return;
        }

        throw new InvalidOperationException("An operator with general VM write permission must not execute previously queued adoption.");
    }

    private static T Data<T>(IActionResult result, int expectedStatus = 200)
    {
        Assert(result is JsonResult { Value: Response<T> }, "Expected a typed business response envelope.");
        JsonResult json = (JsonResult)result;
        Assert(json.StatusCode == expectedStatus, "The response HTTP status does not match the expected result.");
        return ((Response<T>)json.Value!).Data!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task AuthenticatePipelineAsync(DefaultHttpContext context, AdminActor actor, INodeRegistry registry)
    {
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAdminSessionAuthenticator>(new StaticAuthenticator(actor))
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
        builder.Use(async (http, nextMiddleware) =>
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            http.RequestServices = scope.ServiceProvider;
            await nextMiddleware(http);
        });
        builder.UseAuthentication();
        builder.UseAuthorization();
        builder.UseMiddleware<AdminRequestGuardMiddleware>();
        builder.Run(http =>
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        await builder.Build()(context);
    }

    private sealed class StaticAuthenticator(AdminActor actor) : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AdminSessionAuthentication?>(token == _bearerToken ? new(actor, DateTimeOffset.UtcNow.AddHours(1), "hash") : null);
        }
    }

    private sealed class FixtureRegistry : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [new("node-a", "https://127.0.0.1:1", false, "fixture")];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = GetNodes().Single();
            return name.Equals("node-a", StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name)
        {
            return value;
        }

        public IDisposable? OnChange(Action<T, string?> listener)
        {
            return null;
        }
    }

    private sealed class FixtureFactory(FixtureInvoker invoker) : IClusterClientFactory
    {
        public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? client)
        {
            client = new ClusterAgent.ClusterAgentClient(invoker);
            return true;
        }
    }

    private sealed class FixtureInvoker : CallInvoker
    {
        public bool Enabled { get; set; }

        public bool FullEligible { get; set; }

        public Grpc.Core.StatusCode? Failure { get; set; }

        public int AdoptionCalls { get; private set; }

        public AdoptVirtualMachineRequest? LastAdoption { get; private set; }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            if (Failure is { } failure)
            {
                throw new RpcException(new Status(failure, "internal fixture detail must not escape"));
            }

            AdoptionCandidate candidate = new() { Name = "existing", Uuid = _uuid, State = Kvm.Protos.VirtualMachineState.Shutoff, Persistent = true, Eligible = true, ConfigOnly = FullEligible };
            object response;
            switch (method.Name)
            {
                case "ListAdoptionCandidates":
                    AdoptionCandidatesReply list = new() { Enabled = Enabled };
                    if (Enabled)
                    {
                        list.Candidates.Add(candidate);
                    }

                    response = list;
                    break;
                case "GetVirtualMachineAdoptionPreview":
                    AdoptionPreviewReply preview = new()
                    {
                        Candidate = candidate,
                        ConfigurationFingerprint = _fingerprint,
                        PersistentVirtualCpuCount = 4,
                        PersistentMemoryMib = 8192,
                        FullEligible = FullEligible,
                        StorageFingerprint = FullEligible ? _storageFingerprint : string.Empty,
                    };
                    if (FullEligible)
                    {
                        preview.Storage.Add(new AdoptionStorageResource { Target = "sda", File = "existing.qcow2", Kind = "disk", Managed = true, CanResize = true });
                        preview.Storage.Add(new AdoptionStorageResource { File = "base.qcow2", Kind = "backing", Reason = "Backing image is retained." });
                    }

                    response = preview;
                    break;
                case "AdoptVirtualMachine":
                    AdoptionCalls++;
                    LastAdoption = ((AdoptVirtualMachineRequest)(object)request).Clone();
                    response = new VirtualMachineReply
                    {
                        VirtualMachine = new VirtualMachine { Name = "existing", Uuid = _uuid, Persistent = true, ConfigOnly = !LastAdoption.Full, FullAdopted = LastAdoption.Full },
                    };
                    break;
                case "GetVirtualMachineConfig":
                    response = new VirtualMachineConfigReply
                    {
                        Config = new VirtualMachineConfig
                        {
                            Name = "existing",
                            ConfigOnly = !FullEligible,
                            FullAdopted = FullEligible,
                            PersistentVirtualCpuCount = 4,
                            PersistentMemoryMib = 8192,
                            SystemDisk = FullEligible ? new VirtualMachineSystemDisk { File = "existing.qcow2", Target = "sda", SizeGib = 16, Adopted = true, ResizeReason = "Disk has a dependent image." } : null,
                        },
                    };
                    break;
                case "ResizeVirtualMachineDisk":
                    response = new ResizeVirtualMachineDiskReply { SystemDisk = new VirtualMachineSystemDisk { File = "existing.qcow2", Target = "sda", SizeGib = 24, Adopted = true, CanResize = true } };
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected fixture method: {method.Name}");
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

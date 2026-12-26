extern alias ClusterApp;

using Asp.Versioning;
using Asp.Versioning.ApiExplorer;
using Control.Controllers;
using Control.Interface;
using Control.Middlewares;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Text.Json;

public static class AuthenticationRegressionTests
{
    private const string _adminToken = "auth-admin-bearer-token";
    private const string _operatorToken = "auth-operator-bearer-token";
    private const string _rpcToken = "auth-cluster-rpc-secret";

    public static async Task RunAuthenticationRegressionTestsAsync()
    {
        await VerifyJwtTokenServiceAsync();
        await VerifyControlBearerPipelineAsync();
        await VerifyGrpcInterceptorsAsync();
        VerifyAdminRoutingAndVersioning();
        Console.WriteLine("PASS auth: HS256 JWT service, ASP.NET Core Bearer handler, policy authorization, fail-closed guard, x-kvmcontrol-token rejection, gRPC Bearer interceptors and versioned /api/v1/admin routing");
    }

    private static async Task VerifyJwtTokenServiceAsync()
    {
        string signingKey = "kvmcontrol-regression-jwt-signing-key-32bytes!";
        JwtOptions options = new() { Issuer = "KvmControlTest", Audience = "KvmControlAdminTest", SigningKey = signingKey, ExpirationHours = 12 };
        JwtTokenService service = new(options, false);
        AdminActor actor = new("actor-jwt-1", "alice", "Alice", "operator", false, ["node-a"]);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IssuedJwtToken issued = service.Issue(actor, now);
        Assert(issued.Token.Split('.').Length == 3 && issued.Token.StartsWith("eyJ", StringComparison.Ordinal), "Issued token must be a compact three-segment JWT.");
        ValidatedJwtToken? valid = await service.ValidateAsync(issued.Token);
        Assert(valid is not null && valid.UserId == actor.Id && valid.SessionId == issued.SessionId, "Valid JWT must return matching subject and jti.");

        string[] segments = issued.Token.Split('.');
        string tampered = $"{segments[0]}.{segments[1]}.{(segments[2][0] == 'a' ? 'b' : 'a')}{segments[2][1..]}";
        Assert(await service.ValidateAsync(tampered) is null, "Tampered JWT signature must be rejected.");
        Assert(await service.ValidateAsync("opaque-legacy-session-token") is null, "Opaque non-JWT session tokens must be rejected.");

        JwtTokenService wrongKey = new(new JwtOptions { Issuer = options.Issuer, Audience = options.Audience, SigningKey = "different-regression-jwt-signing-key-32bytes!" }, false);
        JwtTokenService wrongIssuer = new(new JwtOptions { Issuer = "OtherIssuer", Audience = options.Audience, SigningKey = signingKey }, false);
        JwtTokenService wrongAudience = new(new JwtOptions { Issuer = options.Issuer, Audience = "OtherAudience", SigningKey = signingKey }, false);
        Assert(await wrongKey.ValidateAsync(issued.Token) is null, "JWT signed with a different key must be rejected.");
        Assert(await wrongIssuer.ValidateAsync(issued.Token) is null, "JWT with mismatched issuer must be rejected.");
        Assert(await wrongAudience.ValidateAsync(issued.Token) is null, "JWT with mismatched audience must be rejected.");

        IssuedJwtToken expired = service.Issue(actor, now.AddHours(-13));
        Assert(await service.ValidateAsync(expired.Token) is null, "Expired JWT must be rejected.");

        bool threw = false;
        try
        {
            _ = new JwtTokenService(new JwtOptions(), false);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Assert(threw, "Non-Development JwtTokenService must fail closed when Jwt:SigningKey is missing.");
    }

    private static async Task VerifyControlBearerPipelineAsync()
    {
        AdminActor admin = new("admin-id", "root", "Root", "administrator", true, []);
        AdminActor nodeOperator = new("op-id", "op", "Operator", "operator", false, ["node-a"]);
        StubAuthenticator authenticator = new(new Dictionary<string, AdminSessionAuthentication>(StringComparer.Ordinal)
        {
            [_adminToken] = new(admin, DateTimeOffset.UtcNow.AddHours(12), "admin-hash"),
            [_operatorToken] = new(nodeOperator, DateTimeOffset.UtcNow.AddHours(12), "op-hash"),
        });
        StubRegistry registry = new();
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAdminSessionAuthenticator>(authenticator)
            .AddSingleton<INodeRegistry>(registry)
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
            .AddSingleton<IAuthorizationHandler, AdminSuperAdminAuthorizationHandler>()
            .AddAuthorization()
            .BuildServiceProvider();

        ApplicationBuilder builder = new(services);
        builder.Use(async (context, next) =>
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            context.RequestServices = scope.ServiceProvider;
            await next(context);
        });
        builder.UseMiddleware<ApiResponseMiddleware>();
        builder.UseAuthentication();
        builder.UseAuthorization();
        builder.UseMiddleware<AdminRequestGuardMiddleware>();
        builder.Run(context =>
        {
            context.Response.StatusCode = context.GetEndpoint() is null
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        RequestDelegate pipeline = builder.Build();

        // 1. Valid Bearer token on [AdminPermission] endpoint within node scope succeeds and binds identity.
        DefaultHttpContext authorized = CreateContext("GET", "/api/v1/admin/clusters/node-a/vm", "node-a", new AdminPermissionAttribute("vm.read"));
        authorized.Request.Headers.Authorization = $"Bearer {_operatorToken}";
        await pipeline(authorized);
        Assert(authorized.Response.StatusCode == StatusCodes.Status200OK, "Valid Bearer token on authorized node must succeed.");
        Assert(AdminIdentity.Get(authorized)?.Id == nodeOperator.Id && authorized.User.Identity?.IsAuthenticated == true, "Bearer handler must populate AdminIdentity and ClaimsPrincipal.");
        Assert(authorized.Response.Headers.CacheControl == "no-store", "Authenticated /api/v1/admin responses must set Cache-Control: no-store.");

        // 2. Legacy x-kvmcontrol-token header without Authorization: Bearer is rejected with 401 + Bearer challenge.
        DefaultHttpContext legacyHeader = CreateContext("GET", "/api/v1/admin/clusters/node-a/vm", "node-a", new AdminPermissionAttribute("vm.read"));
        legacyHeader.Request.Headers["x-kvmcontrol-token"] = _adminToken;
        await pipeline(legacyHeader);
        AssertUnauthorizedEnvelope(legacyHeader, "Legacy x-kvmcontrol-token header must be rejected with 401 Bearer challenge.");

        // 3. Missing, malformed, duplicate, oversized, whitespace or unknown Bearer tokens return 401 envelope.
        foreach (Action<DefaultHttpContext> configure in new Action<DefaultHttpContext>[]
        {
            _ => { },
            ctx => ctx.Request.Headers.Authorization = $"Basic {_adminToken}",
            ctx => ctx.Request.Headers.Authorization = new Microsoft.Extensions.Primitives.StringValues([$"Bearer {_adminToken}", $"Bearer {_operatorToken}"]),
            ctx => ctx.Request.Headers.Authorization = $"Bearer {new string('x', 1025)}",
            ctx => ctx.Request.Headers.Authorization = "Bearer    ",
            ctx => ctx.Request.Headers.Authorization = "Bearer unknown-session-token",
        })
        {
            DefaultHttpContext invalid = CreateContext("GET", "/api/v1/admin/clusters/node-a/vm", "node-a", new AdminPermissionAttribute("vm.read"));
            configure(invalid);
            await pipeline(invalid);
            AssertUnauthorizedEnvelope(invalid, "Missing or invalid Bearer credentials must return 401 envelope.");
        }

        // 4. Valid Bearer token missing permission, targeting disallowed node, or blank node returns 403 envelope.
        DefaultHttpContext wrongPerm = CreateContext("DELETE", "/api/v1/admin/clusters/node-a/vm/vm-a", "node-a", new AdminPermissionAttribute("vm.adopt"));
        wrongPerm.Request.Headers.Authorization = $"Bearer {_operatorToken}";
        await pipeline(wrongPerm);
        AssertForbiddenEnvelope(wrongPerm, "Lacking required permission must return 403 envelope.");

        DefaultHttpContext wrongNode = CreateContext("GET", "/api/v1/admin/clusters/node-b/vm", "node-b", new AdminPermissionAttribute("vm.read"));
        wrongNode.Request.Headers.Authorization = $"Bearer {_operatorToken}";
        await pipeline(wrongNode);
        AssertForbiddenEnvelope(wrongNode, "Out-of-scope node access must return 403 envelope.");

        DefaultHttpContext emptyNode = CreateContext("GET", "/api/v1/admin/clusters/ /vm", " ", new AdminPermissionAttribute("vm.read"));
        emptyNode.Request.Headers.Authorization = $"Bearer {_adminToken}";
        await pipeline(emptyNode);
        AssertForbiddenEnvelope(emptyNode, "Blank route node must fail closed with 403.");

        // 5. [AllowAnonymous] login endpoint passes through without Authorization header.
        DefaultHttpContext anonymous = CreateContext("POST", "/api/v1/admin/auth/login", null, new AllowAnonymousAttribute());
        await pipeline(anonymous);
        Assert(anonymous.Response.StatusCode == StatusCodes.Status200OK, "[AllowAnonymous] endpoint must not require Bearer token.");

        // 6. [AdminSelfService] endpoint requires authentication and allows any authenticated actor.
        DefaultHttpContext meUnauth = CreateContext("GET", "/api/v1/admin/auth/me", null, new AuthorizeAttribute { AuthenticationSchemes = AdminAuthenticationDefaults.Scheme }, new AdminSelfServiceAttribute());
        await pipeline(meUnauth);
        AssertUnauthorizedEnvelope(meUnauth, "Self-service endpoints must reject unauthenticated requests with 401.");

        DefaultHttpContext meAuth = CreateContext("GET", "/api/v1/admin/auth/me", null, new AuthorizeAttribute { AuthenticationSchemes = AdminAuthenticationDefaults.Scheme }, new AdminSelfServiceAttribute());
        meAuth.Request.Headers.Authorization = $"Bearer {_operatorToken}";
        await pipeline(meAuth);
        Assert(meAuth.Response.StatusCode == StatusCodes.Status200OK, "[AdminSelfService] must allow authenticated actors.");

        // 7. Unknown /api/v{version}/admin routes pass through to 404 rather than returning 401/403.
        DefaultHttpContext unknownUnauth = CreateContext("GET", "/api/v1/admin/future", null);
        await pipeline(unknownUnauth);
        Assert(unknownUnauth.Response.StatusCode == StatusCodes.Status404NotFound, "Unauthenticated requests to unknown /api/v1/admin routes must return 404.");
        AssertEnvelopeCode(unknownUnauth, (int)Control.Model.Response.ResponseCode.NotFound);

        DefaultHttpContext unknownAuth = CreateContext("GET", "/api/v1/admin/future", null);
        unknownAuth.Request.Headers.Authorization = $"Bearer {_adminToken}";
        await pipeline(unknownAuth);
        Assert(unknownAuth.Response.StatusCode == StatusCodes.Status404NotFound, "Authenticated requests to unknown /api/v1/admin routes must return 404.");
        AssertEnvelopeCode(unknownAuth, (int)Control.Model.Response.ResponseCode.NotFound);

        // 8. Endpoint missing explicit authorization declaration fails closed with 403 even when authenticated.
        DefaultHttpContext undeclared = CreateContext("GET", "/api/v1/admin/undeclared", null, new AuthorizeAttribute { AuthenticationSchemes = AdminAuthenticationDefaults.Scheme });
        undeclared.Request.Headers.Authorization = $"Bearer {_adminToken}";
        await pipeline(undeclared);
        AssertForbiddenEnvelope(undeclared, "Endpoints lacking AdminPermission, AdminSelfService or AdminSuperAdmin must fail closed with 403.");

        // 8b. [AdminSuperAdmin] allows builtin administrator and denies non-super-admin actors.
        DefaultHttpContext superAllowed = CreateContext("PUT", "/api/v1/admin/resources/nodes/1/agentbinding", null, new AdminSuperAdminAttribute());
        superAllowed.Request.Headers.Authorization = $"Bearer {_adminToken}";
        await pipeline(superAllowed);
        Assert(superAllowed.Response.StatusCode == StatusCodes.Status200OK, "[AdminSuperAdmin] must allow builtin administrator.");

        DefaultHttpContext superDenied = CreateContext("PUT", "/api/v1/admin/resources/nodes/1/agentbinding", null, new AdminSuperAdminAttribute());
        superDenied.Request.Headers.Authorization = $"Bearer {_operatorToken}";
        await pipeline(superDenied);
        AssertForbiddenEnvelope(superDenied, "[AdminSuperAdmin] must deny non-administrator accounts.");

        // 9. Non-admin paths (including consoles, static UI, and removed legacy /admin/v1 prefix) bypass admin Bearer authentication.
        foreach (string path in new[] { "/api/v1/consoles", "/ui/index.html", "/admin/v1/clusters" })
        {
            DefaultHttpContext nonAdmin = CreateContext("GET", path, null, new AllowAnonymousAttribute());
            await pipeline(nonAdmin);
            Assert(nonAdmin.Response.StatusCode == StatusCodes.Status200OK, "Non-admin routes must bypass admin Bearer authentication.");
        }
    }

    private static async Task VerifyGrpcInterceptorsAsync()
    {
        ClusterApp::Cluster.Services.ClusterAuthenticationInterceptor server = new(Options.Create(new ClusterApp::Cluster.Models.Options.RpcOptions { Token = _rpcToken }));

        // Valid authorization: Bearer token passes unary and duplex streaming.
        Metadata valid = new() { { "authorization", $"Bearer {_rpcToken}" } };
        bool unaryCalled = false;
        await server.UnaryServerHandler<string, string>("req", new StubServerCallContext(valid), (_, _) =>
        {
            unaryCalled = true;
            return Task.FromResult("ok");
        });
        Assert(unaryCalled, "Valid Bearer RPC metadata must pass UnaryServerHandler.");

        bool streamCalled = false;
        await server.DuplexStreamingServerHandler<string, string>(null!, null!, new StubServerCallContext(new Metadata { { "authorization", $"bearer {_rpcToken}" } }), (_, _, _) =>
        {
            streamCalled = true;
            return Task.CompletedTask;
        });
        Assert(streamCalled, "Case-insensitive Bearer RPC scheme must pass DuplexStreamingServerHandler.");

        // Reject legacy header, missing, duplicate, non-Bearer, empty token, wrong token.
        foreach (Metadata headers in new Metadata[]
        {
            [],
            new() { { "x-kvmcontrol-token", _rpcToken } },
            new() { { "authorization", _rpcToken } },
            new() { { "authorization", $"Basic {_rpcToken}" } },
            new() { { "authorization", "Bearer   " } },
            new() { { "authorization", "Bearer wrong-token" } },
            new() { { "authorization", $"Bearer {_rpcToken}" }, { "authorization", $"Bearer {_rpcToken}" } },
        })
        {
            await ExpectUnauthenticatedAsync(() => server.UnaryServerHandler<string, string>("req", new StubServerCallContext(headers), (_, _) => Task.FromResult("no")));
            await ExpectUnauthenticatedAsync(() => server.DuplexStreamingServerHandler<string, string>(null!, null!, new StubServerCallContext(headers), (_, _, _) => Task.CompletedTask));
        }

        // Empty server RpcOptions.Token rejects even matching requests.
        ClusterApp::Cluster.Services.ClusterAuthenticationInterceptor unconfigured = new(Options.Create(new ClusterApp::Cluster.Models.Options.RpcOptions { Token = string.Empty }));
        await ExpectUnauthenticatedAsync(() => unconfigured.UnaryServerHandler<string, string>("req", new StubServerCallContext(valid), (_, _) => Task.FromResult("no")));

        // Control client interceptor writes authorization: Bearer <token> and strips pre-existing authorization or legacy headers.
        CapturingCallInvoker invoker = new();
        CallInvoker intercepted = invoker.Intercept(new Control.Services.ClusterAuthenticationInterceptor(_rpcToken));
        Metadata preExisting = new() { { "authorization", "Bearer stale" }, { "x-trace", "1" } };
        Method<string, string> unaryMethod = new(MethodType.Unary, "svc", "Unary", Marshaller<string>(), Marshaller<string>());
        Method<string, string> duplexMethod = new(MethodType.DuplexStreaming, "svc", "Duplex", Marshaller<string>(), Marshaller<string>());
        _ = intercepted.AsyncUnaryCall(unaryMethod, null, new CallOptions(preExisting), "req");
        AssertClientHeaders(invoker.LastOptions!.Value.Headers!);
        _ = intercepted.AsyncDuplexStreamingCall(duplexMethod, null, new CallOptions(preExisting));
        AssertClientHeaders(invoker.LastOptions!.Value.Headers!);
    }

    private static void VerifyAdminRoutingAndVersioning()
    {
        Assert(AdminApiPath.IsAdminApiPath("/api/v1/admin"), "/api/v1/admin must match AdminApiPath.");
        Assert(AdminApiPath.IsAdminApiPath("/api/v1/admin/clusters"), "/api/v1/admin/clusters must match AdminApiPath.");
        Assert(AdminApiPath.IsAdminApiPath("/api/v2/admin/clusters"), "/api/v2/admin/clusters must match AdminApiPath.");
        Assert(AdminApiPath.IsAdminApiPath("/api/v1.0/admin/auth/login"), "/api/v1.0/admin/auth/login must match AdminApiPath.");
        Assert(!AdminApiPath.IsAdminApiPath("/api/v1/consoles"), "/api/v1/consoles must never match AdminApiPath.");
        Assert(!AdminApiPath.IsAdminApiPath("/admin/v1/clusters"), "Legacy /admin/v1 prefix must not match AdminApiPath.");
        Assert(!AdminApiPath.IsAdminApiPath("/api/admin/clusters"), "Unversioned /api/admin prefix must not match AdminApiPath.");
        Assert(!AdminApiPath.IsAdminApiPath("/api/v/admin"), "Invalid version segment must not match AdminApiPath.");

        Assert(AdminApiPath.IsAdminClusterPath("/api/v1/admin/clusters"), "/api/v1/admin/clusters must match IsAdminClusterPath.");
        Assert(AdminApiPath.IsAdminClusterPath("/api/v1/admin/clusters/node-a/vm"), "/api/v1/admin/clusters/node-a/vm must match IsAdminClusterPath.");
        Assert(!AdminApiPath.IsAdminClusterPath("/api/v1/admin/auth/login"), "/api/v1/admin/auth/login must not match IsAdminClusterPath.");

        Assert(AdminApiPath.IsMetadataOnlyPath("/api/v1/admin/clusters/node-a/vms/vm-a/metadata"), "Versioned metadata path must match IsMetadataOnlyPath.");
        Assert(!AdminApiPath.IsMetadataOnlyPath("/api/v1/admin/clusters/node-a/vms/vm-a/config"), "Non-metadata path must not match IsMetadataOnlyPath.");
        Assert(!AdminApiPath.IsMetadataOnlyPath("/api/v1/admin/clusters/node-a/vm/vm-a/metadata"), "Legacy singular vm metadata path must not match IsMetadataOnlyPath.");
        Assert(!AdminApiPath.IsMetadataOnlyPath("/admin/v1/clusters/node-a/vms/vm-a/metadata"), "Legacy metadata path must not match IsMetadataOnlyPath.");

        Assert(AdminApiPath.IsVersionSegment("v1") && AdminApiPath.IsVersionSegment("V2") && AdminApiPath.IsVersionSegment("v1.0"), "Valid version segments must be recognized.");
        Assert(!AdminApiPath.IsVersionSegment("v1.") && !AdminApiPath.IsVersionSegment("v.1") && !AdminApiPath.IsVersionSegment("v") && !AdminApiPath.IsVersionSegment("1"), "Malformed version segments must be rejected.");

        Type[] adminControllers = typeof(AdminControllerBase).Assembly
            .GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && type.IsSubclassOf(typeof(AdminControllerBase)))
            .ToArray();
        Assert(adminControllers.Length == 22, "Expected all 22 Admin controllers to inherit AdminControllerBase.");
        foreach (Type controller in adminControllers)
        {
            Assert(controller.GetCustomAttribute<AreaAttribute>(true) is null, $"{controller.Name} must not declare [Area].");
            ApiVersionAttribute[] versions = controller.GetCustomAttributes<ApiVersionAttribute>(false).ToArray();
            Assert(versions.Any(attribute => attribute.Versions.Contains(new ApiVersion(1, 0))), $"{controller.Name} must declare [ApiVersion(\"1.0\")].");
            RouteAttribute? route = controller.GetCustomAttribute<RouteAttribute>(false);
            string template = route?.Template ?? string.Empty;
            Assert(template.StartsWith("/api/v{version:apiVersion}/admin", StringComparison.Ordinal), $"{controller.Name} must declare a versioned /api/v{{version:apiVersion}}/admin route.");
            Assert(!template.Contains("/admin/v1", StringComparison.OrdinalIgnoreCase), $"{controller.Name} route must not reference legacy /admin/v1.");
        }

        WebApplicationBuilder routeBuilder = WebApplication.CreateBuilder();
        IServiceCollection routeServices = routeBuilder.Services;
        routeServices.AddRouting(options => options.LowercaseUrls = true);
        routeServices.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ReportApiVersions = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        })
            .AddMvc()
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });
        routeServices.AddControllers(options => options.Conventions.Add(new AdminEndpointPermissionConvention()))
            .AddApplicationPart(typeof(AdminControllerBase).Assembly);

        using WebApplication routeApp = routeBuilder.Build();
        IServiceProvider routeProvider = routeApp.Services;
        IReadOnlyList<ApiVersionDescription> versionDescriptions = routeApp.DescribeApiVersions();
        Assert(versionDescriptions.Any(description => description.GroupName == "v1"), "ApiExplorer must expose v1 version description.");

        IApiDescriptionGroupCollectionProvider apiExplorer = routeProvider.GetRequiredService<IApiDescriptionGroupCollectionProvider>();
        ApiDescriptionGroup? v1Group = apiExplorer.ApiDescriptionGroups.Items.SingleOrDefault(group => group.GroupName == "v1");
        Assert(v1Group is not null && v1Group.Items.Count > 0, "ApiExplorer v1 group must contain Admin API endpoints.");

        string[] paths = v1Group!.Items
            .Select(item => item.RelativePath ?? string.Empty)
            .ToArray();
        Assert(paths.All(path => path.StartsWith("api/v1/admin/", StringComparison.Ordinal) || path == "api/v1/admin"), "Every Admin API route in ApiExplorer v1 must begin with api/v1/admin.");
        Assert(paths.All(path => !path.Contains("admin/v1", StringComparison.OrdinalIgnoreCase) && !path.Contains("Admin", StringComparison.Ordinal)), "ApiExplorer routes must be lowercase and free of admin/v1.");
        Assert(paths.All(path => !path.Contains('-')), "All Admin API v1 routes must be hyphen-free.");
        Assert(v1Group.Items.All(item => item.SupportedResponseTypes.All(rt => rt.StatusCode != StatusCodes.Status201Created)), "Admin API endpoints must not return HTTP 201 Created.");
        foreach (string expectedPath in new[]
        {
            "api/v1/admin/auth/login",
            "api/v1/admin/audits",
            "api/v1/admin/access/users/{id}",
            "api/v1/admin/access/roles/{id}",
            "api/v1/admin/resources/nodegroups",
            "api/v1/admin/resources/nodes/{id}/agentbinding",
            "api/v1/admin/clusters",
            "api/v1/admin/clusters/{node}/operations",
            "api/v1/admin/clusters/{node}/operations/{id}/cancel",
            "api/v1/admin/clusters/{node}/diagnostics",
            "api/v1/admin/clusters/{node}/vms",
            "api/v1/admin/clusters/{node}/vms/power/batch",
            "api/v1/admin/clusters/{node}/vms/{name}/policy",
            "api/v1/admin/clusters/{node}/vms/{name}/limits",
            "api/v1/admin/clusters/{node}/vms/{name}/disk",
            "api/v1/admin/clusters/{node}/vms/{name}/consoles",
            "api/v1/admin/clusters/{node}/adoptions/candidates",
            "api/v1/admin/clusters/{node}/networks/natrules",
            "api/v1/admin/images/pathregistrations",
        })
        {
            Assert(paths.Contains(expectedPath, StringComparer.Ordinal), $"Expected ApiExplorer route {expectedPath} was not discovered.");
        }
    }

    private static void AssertClientHeaders(Metadata headers)
    {
        Metadata.Entry[] auth = headers.Where(entry => entry.Key.Equals("authorization", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert(auth.Length == 1 && auth[0].Value == $"Bearer {_rpcToken}", "Client interceptor must emit exactly one authorization: Bearer <token> entry.");
        Assert(!headers.Any(entry => entry.Key.Equals("x-kvmcontrol-token", StringComparison.OrdinalIgnoreCase)), "Client interceptor must never emit x-kvmcontrol-token.");
        Assert(headers.GetValue("x-trace") == "1", "Client interceptor must preserve unrelated headers.");
    }

    private static DefaultHttpContext CreateContext(string method, string path, string? node, params object[] endpointMetadata)
    {
        DefaultHttpContext context = new();
        context.Request.Method = method;
        context.Request.Path = path;
        if (node is not null)
        {
            context.Request.RouteValues["node"] = node;
        }

        context.Response.Body = new MemoryStream();
        if (endpointMetadata.Length > 0)
        {
            context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(endpointMetadata), "auth-regression"));
        }

        return context;
    }

    private static void AssertUnauthorizedEnvelope(HttpContext context, string message)
    {
        Assert(context.Response.StatusCode == StatusCodes.Status401Unauthorized, message);
        Assert(context.Response.Headers.WWWAuthenticate.ToString() == AdminAuthenticationDefaults.Scheme, "401 response must include WWW-Authenticate: Bearer.");
        AssertEnvelopeCode(context, (int)Control.Model.Response.ResponseCode.Unauthorized);
    }

    private static void AssertForbiddenEnvelope(HttpContext context, string message)
    {
        Assert(context.Response.StatusCode == StatusCodes.Status403Forbidden, message);
        AssertEnvelopeCode(context, (int)Control.Model.Response.ResponseCode.Forbidden);
    }

    private static void AssertEnvelopeCode(HttpContext context, int expectedBusinessStatus)
    {
        context.Response.Body.Position = 0;
        using JsonDocument doc = JsonDocument.Parse(context.Response.Body);
        Assert(doc.RootElement.GetProperty("code").GetInt32() == expectedBusinessStatus, "Auth error must preserve the standard JSON business code envelope.");
    }

    private static async Task ExpectUnauthenticatedAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Unauthenticated)
        {
            return;
        }

        throw new InvalidOperationException("Expected StatusCode.Unauthenticated.");
    }

    private static Marshaller<T> Marshaller<T>()
        where T : class
    {
        return new(_ => [], _ => null!);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class StubAuthenticator(IReadOnlyDictionary<string, AdminSessionAuthentication> sessions) : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(sessions.TryGetValue(token, out AdminSessionAuthentication? session) ? session : null);
        }
    }

    private sealed class StubRegistry : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [new("node-a", "https://localhost", false, "rpc", false)];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = GetNodes().Single();
            return name.Equals("node-a", StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class StubServerCallContext(Metadata headers) : ServerCallContext
    {
        protected override string MethodCore => "test";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "127.0.0.1";

        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);

        protected override Metadata RequestHeadersCore => headers;

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore => [];

        protected override Status StatusCore { get; set; }

        protected override WriteOptions? WriteOptionsCore { get; set; }

        protected override AuthContext AuthContextCore => new("none", new Dictionary<string, List<AuthProperty>>());

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        {
            throw new NotSupportedException();
        }

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingCallInvoker : CallInvoker
    {
        public CallOptions? LastOptions { get; private set; }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            LastOptions = options;
            return new AsyncUnaryCall<TResponse>(Task.FromResult<TResponse>(null!), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            LastOptions = options;
            return new AsyncDuplexStreamingCall<TRequest, TResponse>(null!, null!, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });
        }
    }
}

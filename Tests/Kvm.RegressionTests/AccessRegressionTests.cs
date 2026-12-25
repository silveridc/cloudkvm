using Control.Data.Context;
using Control.Interface;
using Control.Middlewares;
using Control.Model;
using Control.Model.Options;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ApiResponse = Control.Model.Response.Response;

public static class AccessRegressionTests
{
    private const string _password = "Access-regression-password-4cd7";
    private const string _replacementPassword = "Access-replacement-password-32be";
    private const string _bearerToken = "Access-regression-bearer-token-91af";
    private const string _responseSecret = "Access-response-secret-1e7a";
    private static readonly AdminActor _fixtureAdmin = new("admin-id", "root", "Root", "administrator", true, []);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static async Task RunAccessRegressionTestsAsync()
    {
        AccessAccountSettingsRegressionTests.VerifyPasswordPolicy();
        VerifyMetadataCompatibility();
        await VerifyUnavailableAuditAsync();
        await DatabaseFixture.RunAsync("access control", RunDatabaseAsync, control: true);
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ControlDatabase sql = fixture.Control;
        ControlDatabase secondSql = new(fixture.ConnectionString);
        AccessStore access = new(sql, Options.Create(new AccessOptions { BootstrapUserName = " ROOT ", BootstrapDisplayName = "Root", BootstrapPassword = _password }));
        AccessStore other = new(secondSql, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await Task.WhenAll(access.InitializeAsync(), other.InitializeAsync());
        AuditWriter audit = new(sql);
        await audit.InitializeAsync();
        Assert((await access.ListUsersAsync()).Count == 1, "Concurrent bootstrap must create exactly one account.");
        AdminLoginResult root = await VerifyAccountsAsync(access, other, sql);
        await AccessAccountSettingsRegressionTests.RunAsync(sql, root.Actor);
        await VerifyAccountAuditRollbackAsync(access, other, audit, sql, root.Actor);
        await VerifyAuditFilterAsync(access, audit, sql, root);
        AdminAccessService accessService = new(access, audit);
        AdminActor readerActor = new("reader-id", "reader", "Reader", "reader", true, []);
        AdminServiceResult<AccessPermissionsResponse> readerPermissions = await accessService.GetPermissionsAsync(readerActor, default);
        Assert(readerPermissions.IsSuccess && readerPermissions.Data is { Roles.Count: 0 }, "Non-access.manage actors must receive empty role lists from access/permissions.");
        AdminServiceResult<AccessPermissionsResponse> adminPermissions = await accessService.GetPermissionsAsync(root.Actor, default);
        Assert(adminPermissions.IsSuccess && adminPermissions.Data is { Roles.Count: >= 3 }, "Builtin administrator must receive role definitions from access/permissions.");
        await VerifyQueueAsync(access, audit, sql, root.Actor);
        await VerifySecretsAsync(sql, root.Token);
    }

    private static void VerifyMetadataCompatibility()
    {
        OperationCacheEntry old = new("old", "key", "hash", "vm.power", "node-a", "owner", OperationStatus.Queued, null, null, null, DateTimeOffset.UtcNow, null);
        string oldJson = JsonSerializer.Serialize(old, _json);
        using JsonDocument document = JsonDocument.Parse(oldJson);
        Dictionary<string, JsonElement> fields = document.RootElement.EnumerateObject().Where(property => property.Name is not ("actor" or "correlationId" or "target")).ToDictionary(property => property.Name, property => property.Value.Clone());
        OperationCacheEntry recovered = JsonSerializer.Deserialize<OperationCacheEntry>(JsonSerializer.Serialize(fields), _json)!;
        Assert(recovered.ToOperation().Actor is null && recovered.ToOperation().Target == "vm.power:node-a", "Old Redis snapshots must deserialize without new actor metadata.");
        OperationActorMetadata actor = OperationActorMetadata.From(_fixtureAdmin);
        ControlOperation operation = new("new", "key", "hash", "vm.power", "node-a", "owner", actor: actor, correlationId: "correlation", target: "node-a/vm-a");
        ControlOperation restored = JsonSerializer.Deserialize<OperationCacheEntry>(JsonSerializer.Serialize(OperationCacheEntry.From(operation), _json), _json)!.ToOperation();
        Assert(restored.Actor == actor && restored.CorrelationId == "correlation" && restored.Target == "node-a/vm-a", "Redis snapshots must preserve the immutable initiator, correlation and target.");
        Console.WriteLine("PASS access: old and new operation metadata round trips");
    }

    private static async Task VerifyUnavailableAuditAsync()
    {
        ControlDatabase unavailable = new("Server=127.0.0.1;Port=1;User ID=kvm_regression;Database=kvm_access_unavailable;Connection Timeout=1;Pooling=false;SslMode=None");
        AuditWriter audit = new(unavailable);
        ActionExecutingContext context = await FilterContextAsync("PUT", "/api/v1/admin/clusters/node-a/vm/vm-a/config", new StaticAuthenticator(_fixtureAdmin), _bearerToken);
        bool invoked = false;
        ManagementAuditFilter filter = new(audit, NullLogger<ManagementAuditFilter>.Instance);
        await filter.OnActionExecutionAsync(context, () =>
        {
            invoked = true;
            return Task.FromResult(Executed(context, ApiResponse.Result(ResponseCode.Success, message: "ok")));
        });
        Assert(!invoked && context.Result is JsonResult { StatusCode: StatusCodes.Status503ServiceUnavailable }, "Audit start failure must return a sanitized 503 before the direct host continuation.");
        Console.WriteLine("PASS access: unavailable audit start prevents direct host mutations");
    }

    private static async Task<AdminLoginResult> VerifyAccountsAsync(AccessStore access, AccessStore other, ControlDatabase sql)
    {
        AdminLoginResult root = await LoginAsync(access, "ROOT", _password);
        Assert(root.Actor.Role == "administrator" && root.Actor.AllNodes && root.ExpiresAt > DateTimeOffset.UtcNow.AddHours(11), "Bootstrap login must normalize the name and issue a fixed twelve-hour session.");
        AdminUserResponse rootUser = (await access.ListUsersAsync()).Single();
        AdminUserResponse second = await access.CreateUserAsync(new("second", "Second", _password, "administrator", true, false, []), root.Actor, "create-second");
        Assert(second.AllNodes && second.Nodes.Count == 0, "Administrators must always have all-node scope.");
        AdminLoginResult secondLogin = await LoginAsync(access, "second", _password);
        await ExpectAccessAsync(() => access.UpdateUserAsync(rootUser.Id, Update(rootUser) with { Enabled = false }, root.Actor, "self-disable"), AccessStoreErrorKind.Forbidden);
        await ExpectAccessAsync(() => access.UpdateUserAsync(rootUser.Id, Update(rootUser) with { Role = "reader" }, root.Actor, "self-downgrade"), AccessStoreErrorKind.Forbidden);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] attempts = new[] { rootUser, second }.Select(async user =>
        {
            await start.Task;
            try
            {
                AdminActor acting = user.Id == rootUser.Id ? secondLogin.Actor : root.Actor;
                await (user.Id == rootUser.Id ? access : other).UpdateUserAsync(user.Id, Update(user) with { Enabled = false }, acting, "concurrent-last-admin");
                return true;
            }
            catch (AccessStoreException exception) when (exception.Kind == AccessStoreErrorKind.Forbidden)
            {
                return false;
            }
        }).ToArray();
        start.SetResult();
        bool[] results = await Task.WhenAll(attempts);
        Assert(results.Count(result => result) == 1 && (await access.ListUsersAsync()).Count(user => user.Enabled && user.Role == "administrator") == 1, "Concurrent disabling across stores must preserve exactly one enabled administrator.");
        AdminActor survivingAdmin = (await access.ListUsersAsync()).Single(user => user.Enabled && user.Role == "administrator").Id == rootUser.Id ? root.Actor : secondLogin.Actor;
        foreach (AdminUserResponse disabled in (await access.ListUsersAsync()).Where(user => !user.Enabled))
        {
            string revokedToken = disabled.Id == rootUser.Id ? root.Token : secondLogin.Token;
            Assert(await access.AuthenticateSessionAsync(revokedToken) is null, "Disabling either administrator must revoke that administrator's existing session.");
            await access.UpdateUserAsync(disabled.Id, Update(disabled) with { Enabled = true }, survivingAdmin, "restore-admin");
            Assert(await access.AuthenticateSessionAsync(revokedToken) is null, "Restoring an administrator must not resurrect a revoked session.");
        }

        root = await LoginAsync(access, "root", _password);
        AdminUserResponse user = await access.CreateUserAsync(new(" SCOPED ", "Scoped", _password, "operator", true, false, ["NODE-A", "node-a"]), root.Actor, "create-scoped");
        Assert(user.UserName == "scoped" && user.Nodes.SequenceEqual(new[] { "node-a" }), "Account and node names must normalize without duplicate grants.");
        AdminLoginResult first = await LoginAsync(access, "scoped", _password);
        AdminLoginResult secondSession = await LoginAsync(other, "scoped", _password);
        AdminSessionAuthentication authenticated = (await access.AuthenticateSessionAsync(first.Token))!;
        Assert(authenticated.Actor.Can("vm.write", "NODE-A") && !authenticated.Actor.Can("vm.write", "node-b") && !authenticated.Actor.Can("access.manage"), "An operator session must respect its current node scope and role.");
        await access.LogoutAsync(authenticated.SessionHash, authenticated.Actor, "logout-one");
        Assert(await access.AuthenticateSessionAsync(first.Token) is null && await access.AuthenticateSessionAsync(secondSession.Token) is not null, "Logout must revoke only the presented session.");
        user = await access.UpdateUserAsync(user.Id, Update(user) with { Enabled = false }, root.Actor, "disable-scoped");
        Assert(await other.AuthenticateSessionAsync(secondSession.Token) is null, "Disabling an account must invalidate sessions immediately across stores.");
        user = await access.UpdateUserAsync(user.Id, Update(user) with { Enabled = true }, root.Actor, "enable-scoped");
        Assert(await other.AuthenticateSessionAsync(secondSession.Token) is null, "Re-enabling an account must not resurrect revoked sessions.");
        AdminLoginResult passwordSession = await LoginAsync(access, "scoped", _password);
        user = await access.UpdateUserAsync(user.Id, Update(user) with { Password = _replacementPassword }, root.Actor, "change-password");
        Assert(await other.AuthenticateSessionAsync(passwordSession.Token) is null && await access.LoginAsync("scoped", _password, "old-password") is null, "A password change must revoke every session and stop the old password.");
        AdminLoginResult currentSession = await LoginAsync(access, "scoped", _replacementPassword);
        user = await access.UpdateUserAsync(user.Id, Update(user) with { Role = "reader", Nodes = ["node-b"] }, root.Actor, "scope-change");
        AdminActor changed = (await other.AuthenticateSessionAsync(currentSession.Token))!.Actor;
        Assert(changed.Can("vm.read", "node-b") && !changed.Can("vm.read", "node-a") && !changed.Can("vm.write", "node-b"), "Existing sessions must observe current role and node changes on the next request.");
        Assert(!await access.CanExecuteAsync(changed.Id, "vm.write", "node-b") && !await access.CanExecuteAsync(changed.Id, "vm.read", "node-a"), "Execution-time authorization must read current scope without resource locks.");

        TaskCompletionSource editStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] edits = Enumerable.Range(0, 8).Select(async index =>
        {
            await editStart.Task;
            try
            {
                await (index % 2 == 0 ? access : other).UpdateUserAsync(user.Id, Update(user) with { DisplayName = $"Writer {index}" }, root.Actor, $"revision-{index}");
                return true;
            }
            catch (AccessStoreException exception) when (exception.Kind == AccessStoreErrorKind.Conflict)
            {
                return false;
            }
        }).ToArray();
        editStart.SetResult();
        Assert((await Task.WhenAll(edits)).Count(result => result) == 1 && (await access.ListUsersAsync()).Single(item => item.Id == user.Id).Revision == user.Revision + 1, "Concurrent same-revision account updates must have one winner.");
        AdminUserResponse locked = await access.CreateUserAsync(new("locked", "Locked", _password, "reader", true, false, []), root.Actor, "create-locked");
        for (int index = 0; index < 5; index++)
        {
            Assert(await access.LoginAsync(locked.UserName, "wrong-password-marker", "failed-login") is null, "Invalid credentials must fail.");
        }

        Assert(await other.LoginAsync(locked.UserName, _password, "locked-correct-password") is null, "Persistent lockout must apply across stores even with the correct password.");
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await TestSql.ExecuteAsync(
                connection,
                null,
                "UPDATE kvm_admin_users SET locked_until=@expired WHERE id=@id",
                default,
                ("expired", DateTime.UtcNow.AddSeconds(-1)),
                ("id", locked.Id));
        }

        await LoginAsync(other, locked.UserName, _password);
        Console.WriteLine($"PASS access MySQL: concurrent bootstrap and last-admin protection, revisions, scopes, logout, disable, password revocation and persistent lockout");
        return root;
    }

    private static async Task VerifyAccountAuditRollbackAsync(AccessStore access, AccessStore other, AuditWriter audit, ControlDatabase sql, AdminActor root)
    {
        AdminUserResponse user = await access.CreateUserAsync(new("audit-rollback", "Rollback", _password, "operator", true, false, ["node-a"]), root, "rollback-account-create");
        AdminLoginResult session = await LoginAsync(access, user.UserName, _password);
        long before;
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        await using (DbCommand command = TestSql.Command(connection, null, "SELECT COUNT(*) FROM audit_events"))
        {
            before = Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }

        await SuspendAuditAsync(sql, true);
        try
        {
            await ExpectDatabaseExceptionAsync(() => access.UpdateUserAsync(user.Id, Update(user) with { UserName = "must-roll-back", DisplayName = "Must roll back", Password = _replacementPassword, Role = "reader", Enabled = false, Nodes = ["node-b"] }, root, "rollback-account-update"));
            await ExpectDatabaseExceptionAsync(() => access.CreateUserAsync(new("unaudited-user", "Must not exist", _password, "reader", true, false, []), root, "rollback-account-create-failure"));
            await ExpectDatabaseExceptionAsync(() => access.DeleteUserAsync(user.Id, user.Revision, root, "rollback-account-delete"));
        }
        finally
        {
            await SuspendAuditAsync(sql, false);
        }

        AdminUserResponse unchanged = (await other.ListUsersAsync()).Single(item => item.Id == user.Id);
        Assert(unchanged.Revision == user.Revision && unchanged.UserName == user.UserName && unchanged.DisplayName == user.DisplayName && unchanged.Role == user.Role && unchanged.Enabled && unchanged.Nodes.SequenceEqual(user.Nodes), "Audit failure must roll back account edits, deletion, scope and revision together.");
        Assert((await access.ListUsersAsync()).All(item => item.UserName != "unaudited-user"), "An account must never be created without its audit event.");
        Assert((await other.AuthenticateSessionAsync(session.Token))?.Actor.Can("vm.write", "node-a") == true, "A rolled-back password/disable update must restore sessions and their original policy.");
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        await using (DbCommand command = TestSql.Command(connection, null, "SELECT COUNT(*) FROM audit_events"))
        {
            Assert(Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == before, "Failed account transactions must not persist partial audit events.");
        }

        await LoginAsync(other, user.UserName, _password);
        Assert(await access.LoginAsync(user.UserName, _replacementPassword, "rollback-password-check") is null, "The replacement password from a rolled-back transaction must not become valid.");
        await audit.WriteAsync(new AuditEntry(root.Id, root.UserName, "test.audit", user.Id, "succeeded", CorrelationId: "rollback-audit-cursor"));
        IReadOnlyList<AuditEventResponse> newest = await audit.ListAsync(2);
        Assert(newest.Count == 2 && newest[0].Id > newest[1].Id, "MySQL audit identities must be generated and listed in descending order.");
        IReadOnlyList<AuditEventResponse> older = await audit.ListAsync(100, newest[^1].Id);
        Assert(older.Count > 0 && older.All(entry => entry.Id < newest[^1].Id), "Audit cursors must exclude the cursor identity and all newer records.");
        Console.WriteLine($"PASS access MySQL: audit-failure rollback includes accounts, revisions, password/session revocation and identity cursor pagination");
    }

    private static async Task VerifyAuditFilterAsync(AccessStore access, AuditWriter audit, ControlDatabase sql, AdminLoginResult root)
    {
        RecordingLogger<ManagementAuditFilter> logger = new();
        ManagementAuditFilter filter = new(audit, logger);
        ActionExecutingContext partial = await FilterContextAsync("PUT", "/api/v1/admin/clusters/node-a/vms/vm-a/config", access, root.Token);
        partial.ActionArguments["request"] = new Control.Model.Requests.UpdateVirtualMachineConfigRequest(2, null, true);
        await filter.OnActionExecutionAsync(partial, () => Task.FromResult(Executed(partial, ApiResponse.Result(ResponseCode.Success, new UpdateVirtualMachineConfigResponse(true, false, _responseSecret, 2, 1024, 1, 1024), "ok"))));
        AuditEventResponse entry = (await audit.ListAsync(100)).Single(item => item.CorrelationId == partial.HttpContext.TraceIdentifier && item.Outcome == "partial");
        Assert(entry.Changes?.GetProperty("persistentApplied").GetBoolean() == true && entry.Changes?.GetProperty("liveApplied").GetBoolean() == false, "Partial live configuration results must retain safe persistent/live flags.");
        ActionExecutingContext console = await FilterContextAsync("POST", "/api/v1/admin/clusters/node-a/vms/vm-a/consoles", access, root.Token);
        JsonResult expected = ApiResponse.Result(ResponseCode.Success, new VncConsoleResponse($"/noVNC/#password={_responseSecret}", DateTimeOffset.UtcNow.AddMinutes(1)), "ok", StatusCodes.Status200OK);
        ActionExecutedContext executed = Executed(console, expected);
        await filter.OnActionExecutionAsync(console, async () =>
        {
            await SuspendAuditAsync(sql, true);
            return executed;
        });
        try
        {
            Assert(ReferenceEquals(executed.Result, expected) && logger.Errors > 0, "Audit completion failure must be logged while preserving the real successful console result.");
        }
        finally
        {
            await SuspendAuditAsync(sql, false);
        }

        Console.WriteLine($"PASS access MySQL: direct audit partial-live flags and completion failures preserve real host results");
    }

    private static async Task VerifyQueueAsync(AccessStore access, AuditWriter audit, ControlDatabase sql, AdminActor root)
    {
        IOptions<OperationOptions> options = Options.Create(new OperationOptions { WorkerCount = 1, QueueCapacity = 2 });
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationCache cache = new(memory, Options.Create(new CacheOptions { InstanceName = $"AccessQueue-{Guid.NewGuid():N}" }), new ControlInstance());
        MutableRegistry registry = new();
        RecordingLogger<OperationQueue> logger = new();
        OperationQueue queue = new(cache, options, audit, access, registry, logger);
        int hostCalls = 0;
        Func<CancellationToken, Task<object?>> work = _ =>
        {
            Interlocked.Increment(ref hostCalls);
            return Task.FromResult<object?>(null);
        };
        await SuspendAuditAsync(sql, true);
        try
        {
            await ExpectExceptionAsync<DbException>(() => queue.EnqueueAsync("accept-failure", "hash", "vm.power", "node-a", work, default, OperationActorMetadata.From(root), "accept-failure"));
            Assert(hostCalls == 0, "Audit acceptance failure must not schedule host work.");
        }
        finally
        {
            await SuspendAuditAsync(sql, false);
        }

        OperationReservation retry = await queue.EnqueueAsync("accept-failure", "hash", "vm.power", "node-a", work, default, OperationActorMetadata.From(root), "start-failure");
        Assert(retry.Result == OperationEnqueueResult.Created, "Audit acceptance failure must release the reservation and capacity for retry.");
        await SuspendAuditAsync(sql, true);
        try
        {
            await RunWorkerAsync(queue, options, retry.Operation!);
            Assert(hostCalls == 0 && retry.Operation!.Status == OperationStatus.Failed, "Audit execution-start failure must prevent the host delegate.");
        }
        finally
        {
            await SuspendAuditAsync(sql, false);
        }

        await queue.GetAsync(retry.Operation!.Id, default);
        AdminUserResponse operatorUser = await access.CreateUserAsync(new("queued", "Queued", _password, "operator", true, false, ["node-a"]), root, "queue-user");
        AdminLoginResult session = await LoginAsync(access, "queued", _password);
        OperationReservation denied = await queue.EnqueueAsync("disabled-actor", "hash", "vm.power", "node-a", work, default, OperationActorMetadata.From(session.Actor), "disabled-actor");
        await access.UpdateUserAsync(operatorUser.Id, Update(operatorUser) with { Enabled = false }, root, "disable-queued-actor");
        await RunWorkerAsync(queue, options, denied.Operation!);
        Assert(hostCalls == 0 && denied.Operation!.GrpcStatusCode == StatusCode.PermissionDenied.ToString(), "A queued operation must revalidate a disabled actor before any host call.");
        OperationReservation maintenance = await queue.EnqueueAsync("maintenance", "hash", "vm.power", "node-a", work, default, OperationActorMetadata.From(root), "maintenance");
        registry.Connection = registry.Connection! with { Maintenance = true };
        await RunWorkerAsync(queue, options, maintenance.Operation!);
        Assert(hostCalls == 0 && maintenance.Operation!.GrpcStatusCode == StatusCode.FailedPrecondition.ToString(), "Maintenance enabled after acceptance must prevent host execution.");
        registry.Connection = registry.Connection with { Maintenance = false };
        OperationReservation success = await queue.EnqueueAsync(
            "successful-host",
            "hash",
            "vm.power",
            "node-a",
            async _ =>
            {
                Interlocked.Increment(ref hostCalls);
                await SuspendAuditAsync(sql, true);
                return _responseSecret;
            },
            default,
            OperationActorMetadata.From(root),
            "successful-host",
            "node-a/vm-a");
        try
        {
            await RunWorkerAsync(queue, options, success.Operation!);
            Assert(hostCalls == 1 && success.Operation!.Status == OperationStatus.Succeeded && logger.Errors > 0, "Terminal audit failure must preserve the successful host state and log the failure.");
        }
        finally
        {
            await SuspendAuditAsync(sql, false);
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => queue.GetAsync(success.Operation!.Id, default)));
        Assert((await audit.ListAsync(100)).Count(item => item.OperationId == success.Operation!.Id && item.Outcome == "succeeded") == 1, "Terminal audit retry must insert exactly one event across concurrent readers.");
        OperationReservation lost = await cache.ReserveAsync("node-a", "vm.power", "owner-lost", "hash", default, OperationActorMetadata.From(root), "owner-lost");
        lost.Operation!.Status = OperationStatus.Aborted;
        lost.Operation.CompletedAt = DateTimeOffset.UtcNow;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => queue.SaveAsync(lost.Operation)));
        Assert((await audit.ListAsync(100)).Count(item => item.OperationId == lost.Operation.Id && item.Outcome == "aborted") == 1, "Concurrent owner-loss terminal saves must deduplicate the Aborted audit event.");
        Console.WriteLine($"PASS access MySQL: queue acceptance/start gates, actor and maintenance revalidation, no rejected host calls, successful outcome preservation and terminal/Aborted deduplication");
    }

    private static async Task RunWorkerAsync(OperationQueue queue, IOptions<OperationOptions> options, ControlOperation operation)
    {
        using OperationWorker worker = new(queue, options, NullLogger<OperationWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await operation.Completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            using CancellationTokenSource stop = new(TimeSpan.FromSeconds(15));
            await worker.StopAsync(stop.Token);
        }
    }

    private static async Task<ActionExecutingContext> FilterContextAsync(string method, string path, IAdminSessionAuthenticator authenticator, string token)
    {
        DefaultHttpContext http = new();
        http.Request.Method = method;
        http.Request.Path = path;
        http.TraceIdentifier = Guid.NewGuid().ToString("N");
        http.Request.Headers.Authorization = $"Bearer {token}";
        http.Request.RouteValues["node"] = "node-a";
        http.Request.RouteValues["name"] = "vm-a";
        http.Response.Body = new MemoryStream();
        string permission = path.EndsWith("/consoles", StringComparison.OrdinalIgnoreCase) ? "vm.console" : "vm.configure";
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AdminPermissionAttribute(permission)), "audit-filter-regression"));
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(authenticator)
            .AddSingleton<INodeRegistry>(new MutableRegistry())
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
        Assert(http.Response.StatusCode == StatusCodes.Status200OK && AdminIdentity.Get(http) is not null, "The Bearer session must establish the actor used by audit filters.");
        RouteData route = new();
        route.Values["node"] = "node-a";
        route.Values["name"] = "vm-a";
        return new ActionExecutingContext(new ActionContext(http, route, new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
    }

    private static ActionExecutedContext Executed(ActionExecutingContext executing, IActionResult result)
    {
        return new ActionExecutedContext(executing, [], executing.Controller) { Result = result };
    }

    private static UpdateAdminUserInput Update(AdminUserResponse user)
    {
        return new(user.Revision, user.DisplayName, null, user.Role, user.Enabled, user.AllNodes, user.Nodes);
    }

    private static async Task<AdminLoginResult> LoginAsync(AccessStore access, string userName, string password)
    {
        return await access.LoginAsync(userName, password, $"login-{userName.ToLowerInvariant()}") ?? throw new InvalidOperationException("Expected valid administrator login.");
    }

    private static async Task SuspendAuditAsync(ControlDatabase sql, bool suspend)
    {
        await DatabaseFixture.RenameTableAsync(sql, suspend ? "audit_events" : "kvm_access_audit_suspended", suspend ? "kvm_access_audit_suspended" : "audit_events");
    }

    private static async Task VerifySecretsAsync(ControlDatabase sql, string sessionToken)
    {
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        await using DbCommand command = TestSql.Command(connection, null, "SELECT * FROM audit_events");
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        string[] secrets = [_password, _replacementPassword, _bearerToken, sessionToken, _responseSecret];
        while (await reader.ReadAsync())
        {
            for (int index = 0; index < reader.FieldCount; index++)
            {
                string value = Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture) ?? string.Empty;
                Assert(secrets.All(secret => !value.Contains(secret, StringComparison.Ordinal)), "Audit columns must exclude passwords, management credentials, console secrets and host return payloads.");
                Assert(!value.Contains("passwordHash", StringComparison.OrdinalIgnoreCase) && !value.Contains("pbkdf2-sha256$", StringComparison.Ordinal), "Audit JSON must never contain credential hashes.");
            }
        }

        Console.WriteLine($"PASS access MySQL: audit secrets and credential hashes absent");
    }

    private static async Task ExpectAccessAsync(Func<Task> action, AccessStoreErrorKind kind)
    {
        try
        {
            await action();
        }
        catch (AccessStoreException exception) when (exception.Kind == kind)
        {
            return;
        }

        throw new InvalidOperationException($"Expected access error {kind}.");
    }

    private static async Task ExpectExceptionAsync<TException>(Func<Task> action)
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
        catch (Exception exception) when (typeof(TException) == typeof(DbException) && TestSql.ContainsDatabaseException(exception))
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static async Task ExpectDatabaseExceptionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (FindDatabaseException(exception) is not null)
        {
            return;
        }

        throw new InvalidOperationException("Expected a database exception.");
    }

    private static DbException? FindDatabaseException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException databaseException)
            {
                return databaseException;
            }
        }

        return null;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class StaticAuthenticator(AdminActor actor) : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AdminSessionAuthentication?>(token == _bearerToken ? new(actor, DateTimeOffset.UtcNow.AddHours(1), "hash") : null);
        }
    }

    private sealed class MutableRegistry : INodeRegistry
    {
        public NodeConnection? Connection { get; set; } = new("node-a", "https://127.0.0.1:1", false, "node-fixture-token");

        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return Connection is null ? [] : [Connection];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = Connection;
            return connection is not null && connection.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public int Errors { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors++;
            }
        }
    }
}

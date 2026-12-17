using Control.Data.Context;
using Control.Middlewares;
using Control.Model.Options;
using Control.Resources;
using Control.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Data.Common;

public static class RbacRegressionTests
{
    private const string _password = "Rbac-regression-password-82bc";
    private const string _bearerToken = "rbac-test-bearer-token";
    private static readonly AdminActor _superAdmin = new("admin-id", "root", "Root", "administrator", true, []);

    public static async Task RunRbacRegressionTestsAsync()
    {
        VerifyCapabilities();
        await VerifyUnknownRoutesAsync();
        await VerifyMetadataMaintenanceAsync();
        await DatabaseFixture.RunAsync("granular RBAC", RunDatabaseAsync, control: true);
    }

    private static void VerifyCapabilities()
    {
        AdminActor power = new("power", "power", "Power only", "custom:power", false, ["node-a"])
        {
            Permissions = ["vm.power"],
        };
        Assert(power.Can("vm.power", "NODE-A") && !power.Can("vm.read", "node-a") && !power.Can("vm.configure", "node-a"), "Granular actions must not imply read or unrelated writes.");
        Assert(!power.Can("vm.power", "node-b") && !power.Can("vm.power.extra", "node-a"), "Node and exact permission boundaries must be preserved.");
        AdminActor legacy = power with { Permissions = ["vm.write", "network.write"] };
        Assert(legacy.Can("vm.create", "node-a") && legacy.Can("vm.resize", "node-a") && legacy.Can("network.nat.delete", "node-a"), "Compatibility aliases must grant their fixed legacy host actions.");
        Assert(!legacy.Can("vm.console", "node-a") && !legacy.Can("vm.adopt", "node-a") && !legacy.Can("vm.metadata.write", "node-a") && !legacy.Can("images.use", "node-a") && !legacy.Can("ipam.allocate", "node-a"), "Compatibility aliases must not grant new or separately controlled actions.");
        AdminActor corrupt = power with { Permissions = ["access.manage", "*", "vm.*"], AllNodes = true };
        Assert(!corrupt.Can("access.manage") && !corrupt.Can("vm.power", "node-a"), "Corrupt custom permissions must never acquire builtin access management or wildcards.");
        AdminActor global = power with { Permissions = ["resources.write", "audit.read", "ipam.manage", "images.manage"] };
        Assert(!global.Can("resources.write") && !global.Can("audit.read"), "Global grants require AllNodes.");
        global = global with { AllNodes = true };
        Assert(global.Can("resources.write") && !global.Can("ipam.manage") && !global.Can("images.manage"), "Object directory management additionally requires its own all-resource scope.");
        global = global with { AllIpPools = true, AllImageVersions = true };
        Assert(global.Can("ipam.manage") && global.Can("images.manage"), "Valid global combinations must remain usable.");
        AdminActor scoped = power with { Permissions = ["ipam.allocate", "images.use"], IpPoolIds = ["pool-a"], ImageVersionIds = ["image-a"] };
        Assert(scoped.CanIpPool("ipam.allocate", "pool-a", "node-a") && !scoped.CanIpPool("ipam.allocate", "pool-b", "node-a") && !scoped.CanIpPool("ipam.allocate", "pool-a", "node-b"), "IP pool and node scopes must intersect.");
        Assert(scoped.CanImage("images.use", "image-a", "node-a") && !scoped.CanImage("images.use", "image-b", "node-a") && !scoped.CanImage("images.use", "image-a", "node-b"), "Image and node scopes must intersect.");
        AdminActor operatorActor = new("operator", "operator", "Operator", "operator", true, []);
        Assert(operatorActor.Can("vm.metadata.write") && operatorActor.Can("images.use") && operatorActor.Can("ipam.allocate") && !operatorActor.CanImage("images.use", "image-a") && !operatorActor.CanIpPool("ipam.allocate", "pool-a"), "Builtin operator new capabilities must default to empty object scopes.");
        Assert(_superAdmin.IsSuperAdministrator && _superAdmin.CanImage("images.manage", "image-a", "node-a") && _superAdmin.CanIpPool("ipam.manage", "pool-a", "node-a"), "Super administrator retains all explicit resource scopes.");
        Console.WriteLine("PASS RBAC: granular capabilities, fixed aliases, builtin-only access management and node/object/global scope intersections");
    }

    private static async Task VerifyUnknownRoutesAsync()
    {
        foreach ((string method, string path) in new[]
        {
            ("GET", "/api/v1/admin/auth/future"),
            ("POST", "/api/v1/admin/auth/me"),
            ("POST", "/api/v1/admin/clusters/node-a/vms/vm-a/future"),
            ("DELETE", "/api/v1/admin/clusters/node-a/networks/bridges/name/future"),
            ("GET", "/api/v1/admin/clusters/node-a/vms/vm-a/future"),
        })
        {
            DefaultHttpContext context = new();
            context.Request.Method = method;
            context.Request.Path = path;
            context.Request.RouteValues["node"] = "node-a";
            context.Request.Headers.Authorization = $"Bearer {_bearerToken}";
            context.Response.Body = new MemoryStream();
            bool next = await InvokeAdminPipelineAsync(context, new EmptyRegistry());
            Assert(next && context.Response.StatusCode == StatusCodes.Status404NotFound, "Unknown admin paths must fall through to HTTP 404 instead of 401/403.");
        }

        DefaultHttpContext undeclared = new();
        undeclared.Request.Method = "GET";
        undeclared.Request.Path = "/api/v1/admin/undeclared";
        undeclared.Request.Headers.Authorization = $"Bearer {_bearerToken}";
        undeclared.Response.Body = new MemoryStream();
        undeclared.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AuthorizeAttribute { AuthenticationSchemes = AdminAuthenticationDefaults.Scheme }), "undeclared-regression"));
        bool undeclaredNext = await InvokeAdminPipelineAsync(undeclared, new EmptyRegistry());
        Assert(!undeclaredNext && undeclared.Response.StatusCode == StatusCodes.Status403Forbidden, "Matched endpoints missing permission/self-service/super-admin declarations must fail closed with 403.");

        Console.WriteLine("PASS RBAC: unknown paths return 404 and undeclared endpoints fail closed with 403");
    }

    private static async Task VerifyMetadataMaintenanceAsync()
    {
        foreach ((string path, string permission, bool allowed) in new[]
        {
            ("/api/v1/admin/clusters/node-a/vms/vm-a/metadata", "vm.metadata.write", true),
            ("/api/v1/admin/clusters/node-a/vms/vm-a/config", "vm.configure", false),
            ("/api/v1/admin/clusters/node-a/images/upload", "images.upload", false),
            ("/api/v1/admin/clusters/node-a/ipam/allocate", "ipam.allocate", false),
        })
        {
            DefaultHttpContext context = new();
            context.Request.Method = "PUT";
            context.Request.Path = path;
            context.Request.RouteValues["node"] = "node-a";
            context.Request.Headers.Authorization = $"Bearer {_bearerToken}";
            context.Response.Body = new MemoryStream();
            context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ManagementMetadataOnlyAttribute(), new AdminPermissionAttribute(permission)), "maintenance-regression"));
            bool next = await InvokeAdminPipelineAsync(context, new MaintenanceRegistry());
            Assert(next == allowed && (allowed || context.Response.StatusCode == StatusCodes.Status409Conflict), "Only the explicit metadata PUT may bypass maintenance, never configuration, images or IPAM host writes.");
        }

        Console.WriteLine("PASS RBAC: explicit metadata-only maintenance exemption does not weaken other host writes");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        AccessStore access = new(fixture.Control, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        await access.InitializeAsync();
        AdminActor root = (await access.LoginAsync("root", _password, "rbac-root-login") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        AdminRoleDescriptor powerRole = await access.CreateRoleAsync(new("power-only", "Power only", "No read prerequisites", ["vm.power"]), root, "rbac-role-create");
        await ExpectAsync(AccessStoreErrorKind.Validation, () => access.CreateRoleAsync(new("forbidden", "Forbidden", string.Empty, ["access.manage"]), root, "rbac-role-forbidden"));
        await ExpectAsync(AccessStoreErrorKind.Forbidden, () => access.UpdateRoleAsync("administrator", new(1, "x", "x", string.Empty, []), root, "rbac-builtin-update"));
        await ExpectAsync(AccessStoreErrorKind.Forbidden, () => access.DeleteRoleAsync("reader", 1, root, "rbac-builtin-delete"));
        AdminUserResponse user = await access.CreateUserAsync(new("power", "Power", _password, "custom:" + powerRole.Id, true, false, ["node-a"]), root, "rbac-user-create");
        AdminLoginResult login = await access.LoginAsync("power", _password, "rbac-login") ?? throw new InvalidOperationException("Expected custom account login.");
        Assert(login.Actor.Role == "custom:" + powerRole.Id && login.Actor.RoleRevision == 1 && login.Actor.Can("vm.power", "node-a") && !login.Actor.Can("vm.read", "node-a"), "Custom role must replace raw reader rather than union with it.");
        await using (DbConnection connection = await TestSql.OpenAsync(fixture.Control))
        await using (DbCommand command = TestSql.Command(connection, null, "SELECT role FROM kvm_admin_users WHERE id=@id", ("id", user.Id)))
        {
            Assert((string?)await command.ExecuteScalarAsync() == "reader", "Custom assignment must preserve the legacy raw reader sentinel.");
        }

        await ExpectAsync(AccessStoreErrorKind.Conflict, () => access.DeleteRoleAsync(powerRole.Id, 1, root, "rbac-assigned-delete"));
        AdminRoleDescriptor consoleRole = await access.UpdateRoleAsync(powerRole.Id, new(1, "power-only", "Console only", "Immediate revocation", ["vm.console"]), root, "rbac-role-update");
        AdminSessionAuthentication session = await access.AuthenticateSessionAsync(login.Token) ?? throw new InvalidOperationException("Expected existing session.");
        Assert(session.Actor.RoleRevision == 2 && !session.Actor.Can("vm.power", "node-a") && session.Actor.Can("vm.console", "node-a"), "An existing session must immediately resolve current custom role revision and permissions.");
        Assert(!await access.CanExecuteAsync(user.Id, "vm.power", "node-a") && await access.CanExecuteAsync(user.Id, "vm.console", "node-a"), "Queued revalidation must use live granular permissions.");
        await ExpectAsync(AccessStoreErrorKind.Conflict, () => access.UpdateRoleAsync(powerRole.Id, new(1, "power-only", "Stale", string.Empty, []), root, "rbac-stale"));
        await access.UpdateUserAsync(user.Id, Update(user) with { Enabled = false }, root, "rbac-disable");
        await ExpectAsync(AccessStoreErrorKind.Validation, () => access.UpdateRoleAsync(powerRole.Id, new(2, "power-only", "Global", string.Empty, ["audit.read"]), root, "rbac-disabled-assignee"));
        Assert(await access.GetActorAsync(user.Id) is null && await access.AuthenticateSessionAsync(login.Token) is null, "Disabled accounts must not resolve actors or active sessions.");

        AdminRoleDescriptor directory = await access.CreateRoleAsync(new("directory", "Directory", "Global object scope", ["ipam.manage", "images.manage"]), root, "rbac-directory");
        await ExpectAsync(AccessStoreErrorKind.Validation, () => access.CreateUserAsync(new("bad-global", "Bad", _password, "custom:" + directory.Id, true, true, []), root, "rbac-invalid-global"));
        AdminUserResponse manager = await access.CreateUserAsync(new("manager", "Manager", _password, "custom:" + directory.Id, true, true, []) { AllIpPools = true, AllImageVersions = true }, root, "rbac-manager");
        Assert((await access.GetActorAsync(manager.Id))?.Can("ipam.manage") == true, "Explicit all-resource scope must admit global directory grants.");
        await VerifyAuditRollbackAsync(access, fixture.Control, consoleRole, root);
        await VerifyCorruptRoleAsync(access, fixture.Control, directory, manager);
        await VerifyCurrentActorRecheckAsync(access, root);
        Console.WriteLine($"PASS RBAC MySQL: v3 restart, immutable builtins, raw reader replacement, live sessions, assignee scope validation, revisions, corruption denial and transactional audits");
    }

    private static async Task VerifyAuditRollbackAsync(AccessStore access, ControlDatabase sql, AdminRoleDescriptor role, AdminActor root)
    {
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "rbac_suspended_audit");
        try
        {
            try
            {
                await access.UpdateRoleAsync(role.Id, new(role.Revision, role.Name, "Must roll back", string.Empty, ["vm.delete"]), root, "rbac-rollback");
                throw new InvalidOperationException("Expected audit write failure.");
            }
            catch (Exception exception) when (ContainsDatabaseException(exception))
            {
            }
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "rbac_suspended_audit", "audit_events");
        }

        AdminRoleDescriptor unchanged = (await access.ListRolesAsync()).Single(item => item.Id == role.Id);
        Assert(unchanged.Revision == role.Revision && unchanged.DisplayName == role.DisplayName && unchanged.Permissions.SequenceEqual(role.Permissions), "Role mutations and revisions must roll back with audit failure.");
    }

    private static async Task VerifyCorruptRoleAsync(AccessStore access, ControlDatabase sql, AdminRoleDescriptor role, AdminUserResponse manager)
    {
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        await TestSql.ExecuteAsync(connection, null, "UPDATE kvm_admin_roles SET permissions_json=@permissions WHERE id=@id", default, ("permissions", "[\"access.manage\",\"vm.power\"]"), ("id", role.Id));
        AdminActor current = await access.GetActorAsync(manager.Id) ?? throw new InvalidOperationException("Enabled custom account must still resolve a deny-only actor.");
        Assert(!current.IsSuperAdministrator && current.Permissions.Count == 0 && !current.Can("access.manage") && !current.Can("vm.power", "node-a") && !current.Can("vm.read", "node-a"), "Corrupt custom JSON must deny all grants and never fall back to raw reader.");
    }

    private static async Task VerifyCurrentActorRecheckAsync(AccessStore access, AdminActor rootActor)
    {
        AdminUserResponse root = (await access.ListUsersAsync()).Single(item => item.UserName == "root");
        AdminLoginResult rootLogin = await access.LoginAsync("root", _password, "rbac-root") ?? throw new InvalidOperationException("Expected bootstrap login.");
        await ExpectAsync(AccessStoreErrorKind.Forbidden, () => access.UpdateUserAsync(root.Id, Update(root) with { Role = "operator" }, rootLogin.Actor, "rbac-self-downgrade"));
        await ExpectAsync(AccessStoreErrorKind.Forbidden, () => access.UpdateUserAsync(root.Id, Update(root) with { Enabled = false }, rootActor, "rbac-last-admin"));
        AdminUserResponse second = await access.CreateUserAsync(new("second", "Second", _password, "administrator", true, true, []), rootActor, "rbac-second");
        AdminLoginResult secondLogin = await access.LoginAsync("second", _password, "rbac-second-login") ?? throw new InvalidOperationException("Expected second login.");
        await access.UpdateUserAsync(second.Id, Update(second) with { Role = "reader" }, rootActor, "rbac-demote-second");
        await ExpectAsync(AccessStoreErrorKind.Forbidden, () => access.CreateRoleAsync(new("stale-actor", "Stale actor", string.Empty, []), secondLogin.Actor, "rbac-stale-actor"));
    }

    private static async Task<bool> InvokeAdminPipelineAsync(DefaultHttpContext context, INodeRegistry registry)
    {
        bool next = false;
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAdminSessionAuthenticator>(new StaticAuthenticator())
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
            .AddSingleton<IAuthorizationHandler, AdminSuperAdminAuthorizationHandler>()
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
            next = true;
            ctx.Response.StatusCode = ctx.GetEndpoint() is null ? StatusCodes.Status404NotFound : StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        await builder.Build()(context);
        return next;
    }

    private sealed class StaticAuthenticator : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AdminSessionAuthentication?>(token == _bearerToken ? new(_superAdmin, DateTimeOffset.UtcNow.AddHours(1), "hash") : null);
        }
    }

    private static UpdateAdminUserInput Update(AdminUserResponse user)
    {
        return new(user.Revision, user.DisplayName, null, user.Role, user.Enabled, user.AllNodes, user.Nodes);
    }

    private static async Task ExpectAsync(AccessStoreErrorKind kind, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (AccessStoreException exception) when (exception.Kind == kind)
        {
            return;
        }

        throw new InvalidOperationException($"Expected access store error {kind}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static bool ContainsDatabaseException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class MaintenanceRegistry : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [new("node-a", "https://localhost", false, "test-rpc", true)];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = GetNodes().Single();
            return name == "node-a";
        }
    }

    private sealed class EmptyRegistry : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = null;
            return false;
        }
    }
}

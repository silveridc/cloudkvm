using Control.Data.Context;
using Control.Data.Entity;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Control.Security;

public enum AccessStoreErrorKind
{
    Validation,
    Conflict,
    NotFound,
    Forbidden,
}

public sealed class AccessStoreException(string message, AccessStoreErrorKind kind) : Exception(message)
{
    public AccessStoreErrorKind Kind { get; } = kind;
}

public sealed record AdminLoginResult(AdminActor Actor, string Token, DateTimeOffset ExpiresAt);

public sealed record AdminSessionAuthentication(AdminActor Actor, DateTimeOffset ExpiresAt, string SessionHash);

public sealed record AdminUserResponse(
    string Id,
    string UserName,
    string DisplayName,
    string Role,
    bool Enabled,
    bool AllNodes,
    IReadOnlyList<string> Nodes,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public bool AllIpPools { get; init; }

    public IReadOnlyList<string> IpPoolIds { get; init; } = [];

    public bool AllImageVersions { get; init; }

    public IReadOnlyList<string> ImageVersionIds { get; init; } = [];

    public IReadOnlyList<string> Permissions { get; init; } = [];

    public long RoleRevision { get; init; }
}

public sealed record AdminRoleDescriptor(string Id, string Name, string DisplayName, string Description, IReadOnlyList<string> Permissions, long Revision, bool BuiltIn);

public sealed record CreateAdminRoleInput(string? Name, string? DisplayName, string? Description, IReadOnlyList<string>? Permissions);

public sealed record UpdateAdminRoleInput(long? Revision, string? Name, string? DisplayName, string? Description, IReadOnlyList<string>? Permissions);

public sealed record AccessPermissionsResponse(
    AdminActor Actor,
    IReadOnlyList<AdminRoleDescriptor> Roles,
    IReadOnlyList<string> Permissions)
{
    public IReadOnlyList<AdminPermissionDescriptor> Catalog { get; init; } = AdminPermissions.Catalog;
}

public sealed record CreateAdminUserInput(
    string? UserName,
    string? DisplayName,
    string? Password,
    string? Role,
    bool? Enabled,
    bool? AllNodes,
    IReadOnlyList<string>? Nodes)
{
    public bool? AllIpPools { get; init; }

    public IReadOnlyList<string>? IpPoolIds { get; init; }

    public bool? AllImageVersions { get; init; }

    public IReadOnlyList<string>? ImageVersionIds { get; init; }
}

public sealed record UpdateAdminUserInput(
    long? Revision,
    string? DisplayName,
    string? Password,
    string? Role,
    bool? Enabled,
    bool? AllNodes,
    IReadOnlyList<string>? Nodes)
{
    public string? UserName { get; init; }

    public bool? AllIpPools { get; init; }

    public IReadOnlyList<string>? IpPoolIds { get; init; }

    public bool? AllImageVersions { get; init; }

    public IReadOnlyList<string>? ImageVersionIds { get; init; }
}

public sealed partial class AccessStore(ControlDatabase database, IOptions<AccessOptions> options, JwtTokenService? jwtTokens = null) : IAdminSessionAuthenticator
{
    private const int _passwordIterations = 600000;
    private const int _lockoutThreshold = 5;
    private const int _lockoutMinutes = 15;
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly Regex _nodeName = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.CultureInvariant);
    private readonly JwtTokenService _jwtTokens = jwtTokens ?? JwtTokenService.CreateEphemeral();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        BootstrapSettings bootstrap = ValidateBootstrap(options.Value);
        await database.MigrateAsync(cancellationToken);
        if (bootstrap.UserName is null)
        {
            return;
        }

        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.LockAccessAsync(cancellationToken);
        if (!await context.AdminUsers.AnyAsync(cancellationToken))
        {
            DateTime now = DateTime.UtcNow;
            string id = NewId();
            context.AdminUsers.Add(new AdminUserRow
            {
                Id = id,
                UserName = bootstrap.UserName!,
                DisplayName = bootstrap.DisplayName!,
                Role = "administrator",
                AllNodes = true,
                NodesJson = "[]",
                PasswordHash = HashPassword(bootstrap.Password!),
                Enabled = true,
                Revision = 1,
                CreatedAt = now,
                UpdatedAt = now,
            });
            await context.SaveChangesAsync(cancellationToken);
            AdminUserResponse created = (await FindUserAsync(context, id, false, cancellationToken))!.ToResponse();
            AdminActor system = new("system", "system", "System", "administrator", true, []);
            await WriteAccountAuditAsync(context, system, "access.user.bootstrap", id, null, null, created, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024)
        {
            return null;
        }

        if (token.StartsWith("kvmt_", StringComparison.Ordinal))
        {
            string apiTokenHash = HashToken(token);
            await using ControlDbContext apiContext = database.CreateContext();
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction apiTransaction = await apiContext.Database.BeginTransactionAsync(cancellationToken);
            DateTime apiNow = DateTime.UtcNow;
            ApiTokenRow? apiToken = await apiContext.ApiTokens.AsNoTracking()
                .SingleOrDefaultAsync(row => row.TokenHash == apiTokenHash && !row.Revoked && row.ExpiresAt > apiNow, cancellationToken);
            if (apiToken is null)
            {
                return null;
            }

            AdminDbUser? tokenOwner = await FindUserAsync(apiContext, apiToken.OwnerUserId, false, cancellationToken);
            if (tokenOwner?.Enabled != true)
            {
                return null;
            }

            string[] grantedByToken = JsonSerializer.Deserialize<string[]>(apiToken.PermissionsJson) ?? [];
            AdminActor baseActor = tokenOwner.ToActor();
            string[] intersected = baseActor.Permissions
                .Where(perm => grantedByToken.Contains(perm, StringComparer.Ordinal))
                .ToArray();
            AdminActor scopedActor = baseActor with { Permissions = intersected };
            await apiContext.ApiTokens
                .Where(row => row.Id == apiToken.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastUsedAt, apiNow), cancellationToken);
            await apiTransaction.CommitAsync(cancellationToken);
            return new AdminSessionAuthentication(scopedActor, Utc(apiToken.ExpiresAt), apiTokenHash);
        }

        ValidatedJwtToken? jwt = await _jwtTokens.ValidateAsync(token, cancellationToken);
        if (jwt is null)
        {
            return null;
        }

        // Reuse admin_sessions.hash to store SHA-256(jti) for immediate revocation without a schema change.
        string hash = HashToken(jwt.SessionId);
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        DateTime now = DateTime.UtcNow;
        AdminSessionRow? session = await context.AdminSessions.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Hash == hash && row.UserId == jwt.UserId && row.Expires > now, cancellationToken);
        if (session is null)
        {
            return null;
        }

        AdminDbUser? user = await FindUserAsync(context, session.UserId, false, cancellationToken);
        if (user?.Enabled != true)
        {
            return null;
        }

        AdminActor actor = user.ToActor();
        DateTimeOffset expiresAt = Utc(session.Expires);
        await transaction.CommitAsync(cancellationToken);
        return new AdminSessionAuthentication(actor, expiresAt, hash);
    }

    // Read the current account without taking resource or access locks before a queued host mutation.
    public async Task<bool> CanExecuteAsync(string actorId, string permission, string node, CancellationToken cancellationToken = default)
    {
        AdminActor? current = await GetActorAsync(actorId, cancellationToken);
        return current?.Can(permission, node) == true;
    }

    public async Task<AdminLoginResult?> LoginAsync(string? userName, string? password, string? correlationId, CancellationToken cancellationToken = default)
    {
        string target = SafeLoginTarget(userName);
        string normalizedUserName = TryNormalizeLoginUserName(userName);
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.LockAccessAsync(cancellationToken);
        AdminDbUser? user = await FindUserAsync(context, normalizedUserName, true, cancellationToken);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (user is null)
        {
            await WriteLoginAuditAsync(context, target, "failed", correlationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        if (!user.Enabled || (user.LockedUntil is { } lockedUntil && lockedUntil > now))
        {
            await WriteLoginAuditAsync(context, user.UserName, "failed", correlationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        if (!VerifyPassword(password ?? string.Empty, user.PasswordHash))
        {
            int failCount = user.LockedUntil is not null ? 1 : Math.Min(user.FailCount, _lockoutThreshold - 1) + 1;
            AdminUserRow failedUser = await context.AdminUsers.SingleAsync(row => row.Id == user.Id, cancellationToken);
            failedUser.FailCount = failCount;
            failedUser.LockedUntil = failCount >= _lockoutThreshold ? now.AddMinutes(_lockoutMinutes).UtcDateTime : null;
            await WriteLoginAuditAsync(context, user.UserName, "failed", correlationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        AdminActor actor = user.ToActor();
        IssuedJwtToken issued = _jwtTokens.Issue(actor, now);
        AdminUserRow successfulUser = await context.AdminUsers.SingleAsync(row => row.Id == user.Id, cancellationToken);
        successfulUser.FailCount = 0;
        successfulUser.LockedUntil = null;
        context.AdminSessions.RemoveRange(await context.AdminSessions
            .Where(row => row.UserId == user.Id && row.Expires <= now.UtcDateTime)
            .ToListAsync(cancellationToken));
        context.AdminSessions.Add(new AdminSessionRow
        {
            Hash = HashToken(issued.SessionId),
            UserId = user.Id,
            Expires = issued.ExpiresAt.UtcDateTime,
            Created = now.UtcDateTime,
        });
        await AuditWriter.WriteAsync(
                context,
                new AuditEntry(actor.Id, actor.UserName, "auth.login", actor.Id, "succeeded", CorrelationId: CorrelationId(correlationId)),
                cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AdminLoginResult(actor, issued.Token, issued.ExpiresAt);
    }

    public async Task LogoutAsync(string? sessionHash, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        await InTransactionAsync(
            async context =>
        {
            AdminDbUser? current = await FindUserAsync(context, actor.Id, false, cancellationToken);
            if (current is not null)
            {
                context.AdminSessions.RemoveRange(await context.AdminSessions
                    .Where(row => row.Hash == sessionHash && row.UserId == current.Id)
                    .ToListAsync(cancellationToken));
            }

            await AuditWriter.WriteAsync(
                context,
                new AuditEntry(actor.Id, actor.UserName, "auth.logout", actor.Id, "succeeded", CorrelationId: CorrelationId(correlationId)),
                cancellationToken);
            return true;
        },
            cancellationToken);
    }

    public async Task<AdminUserResponse?> GetUserAsync(string id, CancellationToken cancellationToken = default)
    {
        string key = ValidateId(id);
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        AdminDbUser? user = await FindUserAsync(context, key, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return user?.ToResponse();
    }

    public async Task<IReadOnlyList<AdminUserResponse>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        List<AdminUserRow> rows = await context.AdminUsers.AsNoTracking()
            .OrderBy(row => row.UserName).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        List<AdminUserResponse> users = [];
        foreach (AdminUserRow row in rows)
        {
            users.Add((await ReadUserAsync(context, row, cancellationToken)).ToResponse());
        }

        await transaction.CommitAsync(cancellationToken);
        return users;
    }

    public async Task<AdminUserResponse> CreateUserAsync(CreateAdminUserInput input, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        string userName = NormalizeUserName(input.UserName);
        string displayName = ValidateDisplayName(input.DisplayName);
        string password = ValidatePassword(input.Password, options.Value.MinimumPasswordLength);
        string role = ValidateRole(input.Role);
        bool enabled = input.Enabled ?? throw Validation("enabled is required.");
        bool allNodes = (input.AllNodes ?? throw Validation("allNodes is required.")) || role == "administrator";
        IReadOnlyList<string> nodes = NormalizeNodes(input.Nodes, role, allNodes);
        string id = NewId();
        DateTime now = DateTime.UtcNow;
        try
        {
            return await InTransactionAsync(
                async context =>
            {
                await EnsureAccessActorAsync(context, actor, cancellationToken);
                ResourceScopes scopes = NormalizeResourceScopes(role, input.AllIpPools, input.IpPoolIds, input.AllImageVersions, input.ImageVersionIds);
                IReadOnlyList<string> permissions = await ResolveRolePermissionsAsync(context, role, cancellationToken);
                ValidateGlobalScopes(permissions, allNodes, scopes.AllIpPools, scopes.AllImageVersions);
                context.AdminUsers.Add(new AdminUserRow
                {
                    Id = id,
                    UserName = userName,
                    DisplayName = displayName,
                    Role = role.StartsWith("custom:", StringComparison.Ordinal) ? "reader" : role,
                    AllNodes = allNodes,
                    NodesJson = JsonSerializer.Serialize(nodes),
                    PasswordHash = HashPassword(password),
                    Enabled = enabled,
                    Revision = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
                await context.SaveChangesAsync(cancellationToken);
                await SaveRoleAndScopesAsync(context, id, role, scopes, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
                AdminUserResponse response = (await FindUserAsync(context, id, false, cancellationToken))!.ToResponse();
                await WriteAccountAuditAsync(context, actor, "access.user.create", id, correlationId, null, response, cancellationToken);
                return response;
            },
                cancellationToken);
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            throw Conflict("The user name is already in use.");
        }
    }

    public async Task<AdminUserResponse> UpdateUserAsync(string id, UpdateAdminUserInput input, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        string key = ValidateId(id);
        long revision = input.Revision ?? throw Validation("revision is required.");
        string displayName = ValidateDisplayName(input.DisplayName);
        string role = ValidateRole(input.Role);
        bool enabled = input.Enabled ?? throw Validation("enabled is required.");
        bool allNodes = (input.AllNodes ?? throw Validation("allNodes is required.")) || role == "administrator";
        IReadOnlyList<string> nodes = NormalizeNodes(input.Nodes, role, allNodes);
        if (input.Password is { Length: > 128 })
        {
            throw Validation($"Password must contain {options.Value.MinimumPasswordLength} to 128 non-control characters.");
        }

        string? password = string.IsNullOrWhiteSpace(input.Password) ? null : ValidatePassword(input.Password, options.Value.MinimumPasswordLength);
        try
        {
            return await InTransactionAsync(
                async context =>
            {
                await EnsureAccessActorAsync(context, actor, cancellationToken);
                AdminDbUser current = await FindUserAsync(context, key, false, cancellationToken) ?? throw NotFound("The administrator account was not found.");
                if (revision < 1)
                {
                    throw Validation("revision must be positive.");
                }

                if (current.Revision != revision)
                {
                    throw Conflict("The account changed; reload it and try again.");
                }

                string userName = input.UserName is null ? current.UserName : NormalizeUserName(input.UserName);
                EnsureSelfChangeAllowed(current, actor, enabled, role);
                ResourceScopes scopes = NormalizeResourceScopes(role, input.AllIpPools, input.IpPoolIds, input.AllImageVersions, input.ImageVersionIds, current.ToActor());
                IReadOnlyList<string> permissions = await ResolveRolePermissionsAsync(context, role, cancellationToken);
                ValidateGlobalScopes(permissions, allNodes, scopes.AllIpPools, scopes.AllImageVersions);
                if (current.Role == "administrator" && current.Enabled && (role != "administrator" || !enabled) && await EnabledAdministratorCountAsync(context, cancellationToken) <= 1)
                {
                    throw Forbidden("The last enabled administrator cannot be disabled or downgraded.");
                }

                DateTime now = DateTime.UtcNow;
                string? passwordHash = password is null ? null : HashPassword(password);
                int updated = await context.AdminUsers.Where(row => row.Id == key && row.Revision == revision)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(row => row.UserName, userName)
                            .SetProperty(row => row.DisplayName, displayName)
                            .SetProperty(row => row.Role, role.StartsWith("custom:", StringComparison.Ordinal) ? "reader" : role)
                            .SetProperty(row => row.Enabled, enabled)
                            .SetProperty(row => row.AllNodes, allNodes)
                            .SetProperty(row => row.NodesJson, JsonSerializer.Serialize(nodes))
                            .SetProperty(row => row.PasswordHash, row => passwordHash ?? row.PasswordHash)
                            .SetProperty(row => row.Revision, row => row.Revision + 1)
                            .SetProperty(row => row.UpdatedAt, now)
                            .SetProperty(row => row.FailCount, row => passwordHash == null ? row.FailCount : 0)
                            .SetProperty(row => row.LockedUntil, row => passwordHash == null ? row.LockedUntil : null),
                        cancellationToken);
                if (updated != 1)
                {
                    throw Conflict("The account changed; reload it and try again.");
                }

                // Clear the stale user before tracking dependent scope and session changes.
                foreach (AdminUserRow tracked in context.AdminUsers.Local.Where(row => row.Id == key).ToArray())
                {
                    context.Entry(tracked).State = EntityState.Detached;
                }

                if (password is not null || !enabled || userName != current.UserName)
                {
                    context.AdminSessions.RemoveRange(await context.AdminSessions
                        .Where(row => row.UserId == key).ToListAsync(cancellationToken));
                }

                await SaveRoleAndScopesAsync(context, key, role, scopes, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
                AdminUserResponse response = (await FindUserAsync(context, key, false, cancellationToken))!.ToResponse();
                await WriteAccountAuditAsync(context, actor, "access.user.update", key, correlationId, current.ToResponse(), response, cancellationToken, password is not null);
                return response;
            },
                cancellationToken);
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            throw Conflict("The user name is already in use.");
        }
    }

    public async Task DeleteUserAsync(string id, long? expectedRevision, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        string key = ValidateId(id);
        long revision = expectedRevision ?? throw Validation("revision is required.");
        await InTransactionAsync(
            async context =>
        {
            await EnsureAccessActorAsync(context, actor, cancellationToken);
            AdminDbUser current = await FindUserAsync(context, key, false, cancellationToken) ?? throw NotFound("The administrator account was not found.");
            if (revision < 1)
            {
                throw Validation("revision must be positive.");
            }

            if (string.Equals(current.Id, actor.Id, StringComparison.Ordinal))
            {
                throw Forbidden("The current administrator cannot delete its own account.");
            }

            if (current.Role == "administrator" && current.Enabled && await EnabledAdministratorCountAsync(context, cancellationToken) <= 1)
            {
                throw Forbidden("The last enabled administrator cannot be deleted.");
            }

            if (current.Revision != revision)
            {
                throw Conflict("The account changed; reload it and try again.");
            }

            int deleted = await context.AdminUsers.Where(row => row.Id == key && row.Revision == revision)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted != 1)
            {
                throw Conflict("The account changed; reload it and try again.");
            }

            await WriteAccountAuditAsync(context, actor, "access.user.delete", key, correlationId, current.ToResponse(), new DeletedResponse(), cancellationToken);
            return true;
        },
            cancellationToken);
    }

    private async Task<T> InTransactionAsync<T>(Func<ControlDbContext, Task<T>> action, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // All access writers take this lock before the first consistent read establishes the InnoDB snapshot.
        await context.LockAccessAsync(cancellationToken);
        T result = await action(context);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task EnsureAccessActorAsync(ControlDbContext context, AdminActor actor, CancellationToken cancellationToken)
    {
        if (!actor.Can("access.manage"))
        {
            throw Forbidden("Permission denied.");
        }

        AdminDbUser? current = await FindUserAsync(context, actor.Id, false, cancellationToken);
        if (current is null || !current.Enabled || !current.ToActor().Can("access.manage"))
        {
            throw Forbidden("Permission denied.");
        }
    }

    private static async Task<AdminDbUser?> FindUserAsync(ControlDbContext context, string key, bool byUserName, CancellationToken cancellationToken)
    {
        AdminUserRow? user = byUserName
            ? await context.AdminUsers.SingleOrDefaultAsync(row => row.UserName == key, cancellationToken)
            : await context.AdminUsers.SingleOrDefaultAsync(row => row.Id == key, cancellationToken);
        return user is null ? null : await ReadUserAsync(context, user, cancellationToken);
    }

    private static async Task<AdminDbUser> ReadUserAsync(ControlDbContext context, AdminUserRow user, CancellationToken cancellationToken)
    {
        AdminUserRoleRow? mapping = await context.AdminUserRoles.SingleOrDefaultAsync(row => row.UserId == user.Id, cancellationToken);
        AdminRoleRow? customRole = mapping is null ? null : await context.AdminRoles.SingleOrDefaultAsync(row => row.Id == mapping.CustomRoleId, cancellationToken);
        AdminResourceScopeRow? scopes = await context.AdminResourceScopes.SingleOrDefaultAsync(row => row.UserId == user.Id, cancellationToken);
        string rawRole = user.Role;
        bool custom = mapping is not null;
        string role = custom ? "custom:" + mapping!.CustomRoleId : rawRole;
        bool super = !custom && rawRole == "administrator";
        bool allNodes = super || user.AllNodes;
        bool allIpPools = super || scopes?.AllIpPools == true;
        bool allImages = super || scopes?.AllImageVersions == true;
        IReadOnlyList<string> permissions = custom
            ? customRole is null ? [] : AdminPermissions.Expand(ParseRolePermissions(customRole.PermissionsJson) ?? [])
            : AdminPermissions.ForRole(rawRole);
        long roleRevision = customRole?.Revision ?? 0;
        if (custom && (roleRevision <= 0 || (!allNodes && permissions.Any(AdminPermissions.IsGlobal))
            || (permissions.Contains("ipam.manage", StringComparer.Ordinal) && !allIpPools)
            || (permissions.Contains("images.manage", StringComparer.Ordinal) && !allImages)))
        {
            permissions = [];
        }

        AdminActor actor = new(user.Id, user.UserName, user.DisplayName, role, allNodes, ReadNodes(user.NodesJson))
        {
            Permissions = permissions,
            RoleRevision = roleRevision,
            AllIpPools = allIpPools,
            IpPoolIds = ReadScopeIds(scopes?.IpPoolIdsJson),
            AllImageVersions = allImages,
            ImageVersionIds = ReadScopeIds(scopes?.ImageVersionIdsJson),
        };
        return new AdminDbUser(
            actor.Id,
            actor.UserName,
            actor.DisplayName,
            actor.Role,
            actor.AllNodes,
            actor.Nodes,
            user.PasswordHash,
            user.Enabled,
            user.Revision,
            Utc(user.CreatedAt),
            Utc(user.UpdatedAt),
            user.FailCount,
            user.LockedUntil is null ? null : Utc(user.LockedUntil.Value))
        {
            Actor = actor,
        };
    }

    private static Task<int> EnabledAdministratorCountAsync(ControlDbContext context, CancellationToken cancellationToken)
    {
        return context.AdminUsers.CountAsync(
            row => row.Role == "administrator" && row.Enabled && !context.AdminUserRoles.Any(mapping => mapping.UserId == row.Id),
            cancellationToken);
    }

    private static Task WriteLoginAuditAsync(ControlDbContext context, string target, string outcome, string? correlationId, CancellationToken cancellationToken)
    {
        return AuditWriter.WriteAsync(
            context,
            new AuditEntry("anonymous", target, "auth.login", target, outcome, CorrelationId: CorrelationId(correlationId)),
            cancellationToken);
    }

    private static Task WriteAccountAuditAsync(ControlDbContext context, AdminActor actor, string action, string target, string? correlationId, object? before, object? after, CancellationToken cancellationToken, bool passwordChanged = false)
    {
        string changes = JsonSerializer.Serialize(new AccountAuditPayload(before, after, passwordChanged), _json);
        return AuditWriter.WriteAsync(
            context,
            new AuditEntry(actor.Id, actor.UserName, action, target, "succeeded", CorrelationId: CorrelationId(correlationId), Changes: changes),
            cancellationToken);
    }

    private sealed record AccountAuditPayload(object? Before, object? After, bool PasswordChanged);

    private static DateTimeOffset Utc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static IReadOnlyList<string> ReadNodes(string json)
    {
        try
        {
            string[]? nodes = JsonSerializer.Deserialize<string[]>(json);
            return nodes is null ? [] : nodes.Where(item => item is not null && item.Length <= 63 && _nodeName.IsMatch(item)).Select(item => item.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static BootstrapSettings ValidateBootstrap(AccessOptions value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value.MinimumPasswordLength, 8, nameof(value.MinimumPasswordLength));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.MinimumPasswordLength, 128, nameof(value.MinimumPasswordLength));
        string userName = value.BootstrapUserName?.Trim() ?? string.Empty;
        if (userName.Length == 0)
        {
            return new BootstrapSettings(null, null, null);
        }

        string normalized = NormalizeUserName(userName);
        string password = ValidatePassword(value.BootstrapPassword, value.MinimumPasswordLength);
        string displayName = string.IsNullOrWhiteSpace(value.BootstrapDisplayName) ? normalized : ValidateDisplayName(value.BootstrapDisplayName);
        return new BootstrapSettings(normalized, password, displayName);
    }

    private static string TryNormalizeLoginUserName(string? value)
    {
        string name = value?.Trim() ?? string.Empty;
        return name.Length is > 0 and <= 128 && !name.Any(char.IsControl) ? name.ToLowerInvariant() : string.Empty;
    }

    private static string NormalizeUserName(string? value)
    {
        string result = value?.Trim() ?? string.Empty;
        if (result.Length is < 1 or > 128 || result.Any(char.IsControl))
        {
            throw Validation("User name must contain 1 to 128 non-control characters.");
        }

        return result.ToLowerInvariant();
    }

    private static string ValidateDisplayName(string? value)
    {
        string result = value?.Trim() ?? string.Empty;
        if (result.Length is < 1 or > 256 || result.Any(char.IsControl))
        {
            throw Validation("Display name must contain 1 to 256 non-control characters.");
        }

        return result;
    }

    private static string ValidatePassword(string? value, int minimumLength)
    {
        string result = value ?? string.Empty;
        if (result.Length < minimumLength || result.Length > 128 || result.Any(char.IsControl))
        {
            throw Validation($"Password must contain {minimumLength} to 128 non-control characters.");
        }

        return result;
    }

    private static string ValidateRole(string? value)
    {
        if (value is "administrator" or "operator" or "reader")
        {
            return value;
        }

        return value is not null && value.StartsWith("custom:", StringComparison.Ordinal)
            ? "custom:" + ValidateId(value[7..])
            : throw Validation("Role is invalid.");
    }

    private static IReadOnlyList<string> NormalizeNodes(IReadOnlyList<string>? values, string role, bool allNodes)
    {
        if (values is null || values.Count > 4096)
        {
            throw Validation("Nodes are required and must contain at most 4096 names.");
        }

        HashSet<string> normalized = new(StringComparer.Ordinal);
        foreach (string? value in values)
        {
            string raw = value ?? string.Empty;
            if (raw.Length > 63 || !_nodeName.IsMatch(raw))
            {
                throw Validation("Node names are invalid.");
            }

            normalized.Add(raw.ToLowerInvariant());
        }

        return role == "administrator" || allNodes ? [] : normalized.Order(StringComparer.Ordinal).ToArray();
    }

    private static void EnsureSelfChangeAllowed(AdminDbUser current, AdminActor actor, bool enabled, string role)
    {
        if (!string.Equals(current.Id, actor.Id, StringComparison.Ordinal))
        {
            return;
        }

        if (!enabled || RoleRank(role) < RoleRank(current.Role))
        {
            throw Forbidden("The current administrator cannot disable or downgrade its own account.");
        }
    }

    private static int RoleRank(string role)
    {
        return role switch
        {
            "administrator" => 3,
            "operator" => 2,
            "reader" => 1,
            _ => 0,
        };
    }

    private static string ValidateId(string? value)
    {
        return value is { Length: 32 } && value.All(static character => Uri.IsHexDigit(character))
            ? value.ToLowerInvariant()
            : throw Validation("User id is invalid.");
    }

    private static string SafeLoginTarget(string? value)
    {
        string target = value?.Trim() ?? string.Empty;
        return target.Length is > 0 and <= 128 && !target.Any(char.IsControl) ? target.ToLowerInvariant() : "unknown";
    }

    private static string CorrelationId(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? Guid.NewGuid().ToString("N") : value.Length > 128 ? value[..128] : value;
    }

    private static string NewId()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private static string HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, _passwordIterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${_passwordIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool VerifyPassword(string password, string stored)
    {
        // Existing credentials remain usable when the creation policy is raised.
        if (password.Length is < 8 or > 128 || password.Any(char.IsControl))
        {
            return false;
        }

        string[] pieces = stored.Split('$');
        if (pieces.Length != 4 || pieces[0] != "pbkdf2-sha256" || !int.TryParse(pieces[1], out int iterations) || iterations != _passwordIterations || !TryDecode(pieces[2], out byte[] salt) || !TryDecode(pieces[3], out byte[] expected) || salt.Length != 16 || expected.Length != 32)
        {
            return false;
        }

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool TryDecode(string value, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromBase64String(value);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static AccessStoreException Validation(string message)
    {
        return new AccessStoreException(message, AccessStoreErrorKind.Validation);
    }

    private static AccessStoreException Conflict(string message)
    {
        return new AccessStoreException(message, AccessStoreErrorKind.Conflict);
    }

    private static AccessStoreException NotFound(string message)
    {
        return new AccessStoreException(message, AccessStoreErrorKind.NotFound);
    }

    private static AccessStoreException Forbidden(string message)
    {
        return new AccessStoreException(message, AccessStoreErrorKind.Forbidden);
    }

    private sealed record BootstrapSettings(string? UserName, string? Password, string? DisplayName);

    private sealed record AdminDbUser(
        string Id,
        string UserName,
        string DisplayName,
        string Role,
        bool AllNodes,
        IReadOnlyList<string> Nodes,
        string PasswordHash,
        bool Enabled,
        long Revision,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        int FailCount,
        DateTimeOffset? LockedUntil)
    {
        public required AdminActor Actor { get; init; }

        public AdminActor ToActor()
        {
            return Actor;
        }

        public AdminUserResponse ToResponse()
        {
            return new(Id, UserName, DisplayName, Role, Enabled, AllNodes, Nodes, Revision, CreatedAt, UpdatedAt)
            {
                Permissions = Actor.Permissions.Where(permission => Actor.Can(permission)).ToArray(),
                RoleRevision = Actor.RoleRevision,
                AllIpPools = Actor.AllIpPools,
                IpPoolIds = Actor.IpPoolIds,
                AllImageVersions = Actor.AllImageVersions,
                ImageVersionIds = Actor.ImageVersionIds,
            };
        }
    }
}

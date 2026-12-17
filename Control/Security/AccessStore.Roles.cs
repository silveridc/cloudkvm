using Control.Data.Context;
using Control.Data.Entity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Control.Security;

public sealed partial class AccessStore
{
    private static readonly Regex _roleName = new("\\A[a-z][a-z0-9_.-]{0,63}\\z", RegexOptions.CultureInvariant);

    public async Task<AdminActor?> GetActorAsync(string actorId, CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        AdminDbUser? user = await FindUserAsync(context, actorId, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return user?.Enabled == true ? user.ToActor() : null;
    }

    public async Task<AdminRoleDescriptor?> GetRoleAsync(string id, CancellationToken cancellationToken = default)
    {
        if (id is "administrator" or "operator" or "reader")
        {
            return AdminPermissions.DescribeRoles().Single(role => role.Id == id);
        }

        string key = ValidateId(id.StartsWith("custom:", StringComparison.Ordinal) ? id[7..] : id);
        await using ControlDbContext context = database.CreateContext();
        return await FindRoleAsync(context, key, cancellationToken);
    }

    public async Task<IReadOnlyList<AdminRoleDescriptor>> ListRolesAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        List<AdminRoleDescriptor> roles = [.. AdminPermissions.DescribeRoles()];
        List<AdminRoleRow> rows = await context.AdminRoles.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        roles.AddRange(rows.Select(ReadRole));

        return roles;
    }

    public async Task<AdminRoleDescriptor> CreateRoleAsync(CreateAdminRoleInput input, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        AdminRoleDescriptor role = ValidateRoleInput(NewId(), input.Name, input.DisplayName, input.Description, input.Permissions, 1);
        try
        {
            return await InTransactionAsync(
                async context =>
            {
                await EnsureAccessActorAsync(context, actor, cancellationToken);
                DateTime now = DateTime.UtcNow;
                context.AdminRoles.Add(new AdminRoleRow
                {
                    Id = role.Id,
                    Name = role.Name,
                    DisplayName = role.DisplayName,
                    Description = role.Description,
                    PermissionsJson = JsonSerializer.Serialize(role.Permissions),
                    Revision = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
                await WriteAccountAuditAsync(context, actor, "access.role.create", role.Id, correlationId, null, role, cancellationToken);
                return role;
            },
                cancellationToken);
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            throw Conflict("The role name is already in use.");
        }
    }

    public async Task<AdminRoleDescriptor> UpdateRoleAsync(string id, UpdateAdminRoleInput input, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        string key = ValidateCustomRoleId(id);
        long revision = RequireRevision(input.Revision);
        AdminRoleDescriptor role = ValidateRoleInput(key, input.Name, input.DisplayName, input.Description, input.Permissions, revision + 1);
        try
        {
            return await InTransactionAsync(
                async context =>
            {
                await EnsureAccessActorAsync(context, actor, cancellationToken);
                AdminRoleDescriptor current = await FindRoleAsync(context, key, cancellationToken) ?? throw NotFound("The role was not found.");
                if (current.Revision != revision)
                {
                    throw Conflict("The role changed; reload it and try again.");
                }

                // Disabled assignees must remain valid too; enabling an account must never broaden its scope.
                List<RoleAssigneeScopes> assigneeScopes = await (
                    from assignment in context.AdminUserRoles.AsNoTracking()
                    join user in context.AdminUsers.AsNoTracking() on assignment.UserId equals user.Id
                    join resourceScope in context.AdminResourceScopes.AsNoTracking() on user.Id equals resourceScope.UserId into resourceScopes
                    from resourceScope in resourceScopes.DefaultIfEmpty()
                    where assignment.CustomRoleId == key
                    select new RoleAssigneeScopes(
                        user.AllNodes,
                        resourceScope != null && resourceScope.AllIpPools,
                        resourceScope != null && resourceScope.AllImageVersions)).ToListAsync(cancellationToken);
                foreach (RoleAssigneeScopes assignee in assigneeScopes)
                {
                    ValidateGlobalScopes(
                        role.Permissions,
                        assignee.AllNodes,
                        assignee.AllIpPools,
                        assignee.AllImageVersions);
                }

                int updated = await context.AdminRoles.Where(row => row.Id == key && row.Revision == revision)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(row => row.Name, role.Name)
                            .SetProperty(row => row.DisplayName, role.DisplayName)
                            .SetProperty(row => row.Description, role.Description)
                            .SetProperty(row => row.PermissionsJson, JsonSerializer.Serialize(role.Permissions))
                            .SetProperty(row => row.Revision, row => row.Revision + 1)
                            .SetProperty(row => row.UpdatedAt, DateTime.UtcNow),
                        cancellationToken);
                if (updated != 1)
                {
                    throw Conflict("The role changed; reload it and try again.");
                }

                await WriteAccountAuditAsync(context, actor, "access.role.update", key, correlationId, current, role, cancellationToken);
                return role;
            },
                cancellationToken);
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            throw Conflict("The role name is already in use.");
        }
    }

    public async Task DeleteRoleAsync(string id, long? expectedRevision, AdminActor actor, string? correlationId, CancellationToken cancellationToken = default)
    {
        string key = ValidateCustomRoleId(id);
        long revision = RequireRevision(expectedRevision);
        await InTransactionAsync(
            async context =>
        {
            await EnsureAccessActorAsync(context, actor, cancellationToken);
            AdminRoleDescriptor current = await FindRoleAsync(context, key, cancellationToken) ?? throw NotFound("The role was not found.");
            if (current.Revision != revision)
            {
                throw Conflict("The role changed; reload it and try again.");
            }

            if (await context.AdminUserRoles.AnyAsync(row => row.CustomRoleId == key, cancellationToken))
            {
                throw Conflict("The role is assigned to an account and cannot be deleted.");
            }

            int deleted = await context.AdminRoles.Where(row => row.Id == key && row.Revision == revision)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted != 1)
            {
                throw Conflict("The role changed; reload it and try again.");
            }

            await WriteAccountAuditAsync(context, actor, "access.role.delete", key, correlationId, current, new DeletedResponse(), cancellationToken);
            return true;
        },
            cancellationToken);
    }

    private static AdminRoleDescriptor ValidateRoleInput(string id, string? name, string? displayName, string? description, IReadOnlyList<string>? permissions, long revision)
    {
        string normalizedName = name?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!_roleName.IsMatch(normalizedName) || normalizedName is "administrator" or "operator" or "reader")
        {
            throw Validation("Role name must be a unique non-builtin identifier of 1 to 64 characters.");
        }

        string text = description?.Trim() ?? string.Empty;
        if (text.Length > 1000 || text.Any(character => char.IsControl(character) && character is not '\n' and not '\r' and not '\t'))
        {
            throw Validation("Role description must contain at most 1000 characters.");
        }

        if (permissions is null || permissions.Count > AdminPermissions.Catalog.Count || permissions.Any(permission => permission is null || !AdminPermissions.IsKnown(permission) || permission == "access.manage"))
        {
            throw Validation("Role permissions must be explicit catalog entries; access.manage is builtin-only.");
        }

        return new(id, normalizedName, ValidateDisplayName(displayName), text, permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), revision, false);
    }

    private static string ValidateCustomRoleId(string id)
    {
        if (id is "administrator" or "operator" or "reader")
        {
            throw Forbidden("Builtin roles are immutable.");
        }

        return ValidateId(id.StartsWith("custom:", StringComparison.Ordinal) ? id[7..] : id);
    }

    private static long RequireRevision(long? revision)
    {
        return revision is > 0 and < long.MaxValue ? revision.Value : throw Validation("A positive revision is required.");
    }

    private static async Task<AdminRoleDescriptor?> FindRoleAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        AdminRoleRow? row = await context.AdminRoles.AsNoTracking().SingleOrDefaultAsync(role => role.Id == id, cancellationToken);
        return row is null ? null : ReadRole(row);
    }

    private static AdminRoleDescriptor ReadRole(AdminRoleRow row)
    {
        return new(row.Id, row.Name, row.DisplayName, row.Description, ParseRolePermissions(row.PermissionsJson) ?? [], row.Revision, false);
    }

    private static IReadOnlyList<string>? ParseRolePermissions(string json)
    {
        try
        {
            string[]? permissions = JsonSerializer.Deserialize<string[]>(json);
            if (permissions is null || permissions.Length > AdminPermissions.Catalog.Count || permissions.Any(permission => permission is null || !AdminPermissions.IsKnown(permission) || permission == "access.manage"))
            {
                return null;
            }

            return permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void ValidateGlobalScopes(IReadOnlyList<string> permissions, bool allNodes, bool allIpPools, bool allImageVersions)
    {
        if ((!allNodes && permissions.Any(AdminPermissions.IsGlobal))
            || (permissions.Contains("ipam.manage", StringComparer.Ordinal) && !allIpPools)
            || (permissions.Contains("images.manage", StringComparer.Ordinal) && !allImageVersions))
        {
            throw Validation("Global grants require allNodes; ipam.manage and images.manage also require their all-resource scope.");
        }
    }

    private static async Task SaveRoleAndScopesAsync(ControlDbContext context, string userId, string role, ResourceScopes scopes, CancellationToken cancellationToken)
    {
        AdminUserRoleRow? assignment = await context.AdminUserRoles.SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        if (role.StartsWith("custom:", StringComparison.Ordinal))
        {
            if (assignment is null)
            {
                context.AdminUserRoles.Add(new AdminUserRoleRow { UserId = userId, CustomRoleId = role[7..] });
            }
            else
            {
                assignment.CustomRoleId = role[7..];
            }
        }
        else if (assignment is not null)
        {
            context.AdminUserRoles.Remove(assignment);
        }

        AdminResourceScopeRow? existingScopes = await context.AdminResourceScopes.SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        AdminResourceScopeRow resourceScopes = existingScopes ?? new AdminResourceScopeRow { UserId = userId };
        resourceScopes.AllIpPools = scopes.AllIpPools;
        resourceScopes.IpPoolIdsJson = JsonSerializer.Serialize(scopes.IpPoolIds);
        resourceScopes.AllImageVersions = scopes.AllImageVersions;
        resourceScopes.ImageVersionIdsJson = JsonSerializer.Serialize(scopes.ImageVersionIds);
        if (existingScopes is null)
        {
            context.AdminResourceScopes.Add(resourceScopes);
        }
    }

    private static ResourceScopes NormalizeResourceScopes(string role, bool? allPools, IReadOnlyList<string>? pools, bool? allImages, IReadOnlyList<string>? images, AdminActor? current = null)
    {
        bool super = role == "administrator";
        AdminActor? retained = current?.IsSuperAdministrator == true && !super ? null : current;
        bool allIpPools = super || (allPools ?? retained?.AllIpPools ?? false);
        bool allImageVersions = super || (allImages ?? retained?.AllImageVersions ?? false);
        IReadOnlyList<string> poolIds = NormalizeScopeIds(pools ?? retained?.IpPoolIds ?? []);
        IReadOnlyList<string> imageIds = NormalizeScopeIds(images ?? retained?.ImageVersionIds ?? []);
        return new(allIpPools, allIpPools ? [] : poolIds, allImageVersions, allImageVersions ? [] : imageIds);
    }

    private static IReadOnlyList<string> NormalizeScopeIds(IReadOnlyList<string> ids)
    {
        if (ids.Count > 4096)
        {
            throw Validation("Resource scopes contain at most 4096 IDs.");
        }

        return ids.Select(ValidateId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<string> ReadScopeIds(string? json)
    {
        if (json is null)
        {
            return [];
        }

        try
        {
            string[]? ids = JsonSerializer.Deserialize<string[]>(json);
            return ids is null ? [] : NormalizeScopeIds(ids);
        }
        catch (Exception exception) when (exception is JsonException or AccessStoreException)
        {
            return [];
        }
    }

    private static async Task<IReadOnlyList<string>> ResolveRolePermissionsAsync(ControlDbContext context, string role, CancellationToken cancellationToken)
    {
        if (!role.StartsWith("custom:", StringComparison.Ordinal))
        {
            return AdminPermissions.ForRole(role);
        }

        string roleId = role.Substring(7);
        string? json = await context.AdminRoles.AsNoTracking()
            .Where(row => row.Id == roleId).Select(row => row.PermissionsJson).SingleOrDefaultAsync(cancellationToken);
        return json is not null ? ParseRolePermissions(json) ?? throw Validation("The selected role has invalid permissions.") : throw Validation("The selected role does not exist.");
    }

    private sealed record ResourceScopes(bool AllIpPools, IReadOnlyList<string> IpPoolIds, bool AllImageVersions, IReadOnlyList<string> ImageVersionIds);

    private sealed record RoleAssigneeScopes(bool AllNodes, bool AllIpPools, bool AllImageVersions);
}

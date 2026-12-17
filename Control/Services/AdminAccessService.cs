using Control.Controllers;
using Control.Security;
using ApiResponse = Control.Model.Response.Response;

namespace Control.Services;

public sealed class AdminAccessService(AccessStore accessStore, AuditWriter auditWriter)
{
    public async Task<AdminServiceResult<LoginResponse>> LoginAsync(LoginRequest? request, string? correlationId, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return AdminServiceResult<LoginResponse>.ValidationError("login", Resources.Localization.API.invalid_value);
        }

        AdminLoginResult? result = await accessStore.LoginAsync(request.UserName, request.Password, correlationId, cancellationToken);
        if (result is null)
        {
            return AdminServiceResult<LoginResponse>.Fail(
                Resources.Localization.API.admin_authentication_failed,
                ResponseCode.Unauthorized,
                StatusCodes.Status401Unauthorized);
        }

        return AdminServiceResult<LoginResponse>.Ok(new LoginResponse(result.Token, result.ExpiresAt, result.Actor));
    }

    public AdminServiceResult<CurrentAdminResponse> Me(AdminActor actor, DateTimeOffset? expiresAt)
    {
        return AdminServiceResult<CurrentAdminResponse>.Ok(new CurrentAdminResponse(actor, expiresAt));
    }

    public async Task<AdminServiceResult> LogoutAsync(string? sessionHash, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        await accessStore.LogoutAsync(sessionHash, actor, correlationId, cancellationToken);
        return AdminServiceResult.Ok();
    }

    public async Task<AdminServiceResult<IReadOnlyList<AdminUserResponse>>> ListUsersAsync(CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<AdminUserResponse>>.Ok(await accessStore.ListUsersAsync(cancellationToken));
    }

    public async Task<AdminServiceResult<AdminUserResponse>> GetUserAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            AdminUserResponse? user = await accessStore.GetUserAsync(id, cancellationToken);
            return user is null
                ? AdminServiceResult<AdminUserResponse>.NotFound()
                : AdminServiceResult<AdminUserResponse>.Ok(user);
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminUserResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<AdminUserResponse>> CreateUserAsync(CreateAdminUserInput? request, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return AdminServiceResult<AdminUserResponse>.ValidationError("user", Resources.Localization.API.invalid_value);
        }

        try
        {
            AdminUserResponse user = await accessStore.CreateUserAsync(request, actor, correlationId, cancellationToken);
            return AdminServiceResult<AdminUserResponse>.Ok(user, $"/access/users/{Uri.EscapeDataString(user.Id)}");
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminUserResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<AdminUserResponse>> UpdateUserAsync(string id, UpdateAdminUserInput? request, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return AdminServiceResult<AdminUserResponse>.ValidationError("user", Resources.Localization.API.invalid_value);
        }

        try
        {
            AdminUserResponse user = await accessStore.UpdateUserAsync(id, request, actor, correlationId, cancellationToken);
            return AdminServiceResult<AdminUserResponse>.Ok(user);
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminUserResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteUserAsync(string id, long? revision, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        try
        {
            await accessStore.DeleteUserAsync(id, revision, actor, correlationId, cancellationToken);
            return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
        }
        catch (AccessStoreException exception)
        {
            return AccessError<DeletedResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<AccessPermissionsResponse>> GetPermissionsAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> permissions = actor.Permissions.Where(permission => actor.Can(permission)).ToArray();
        IReadOnlyList<AdminRoleDescriptor> roles = actor.Can("access.manage")
            ? await accessStore.ListRolesAsync(cancellationToken)
            : [];
        return AdminServiceResult<AccessPermissionsResponse>.Ok(new AccessPermissionsResponse(actor, roles, permissions));
    }

    public async Task<AdminServiceResult<IReadOnlyList<AdminRoleDescriptor>>> ListRolesAsync(CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<AdminRoleDescriptor>>.Ok(await accessStore.ListRolesAsync(cancellationToken));
    }

    public async Task<AdminServiceResult<AdminRoleDescriptor>> GetRoleAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            AdminRoleDescriptor? role = await accessStore.GetRoleAsync(id, cancellationToken);
            return role is null
                ? AdminServiceResult<AdminRoleDescriptor>.NotFound()
                : AdminServiceResult<AdminRoleDescriptor>.Ok(role);
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminRoleDescriptor>(exception);
        }
    }

    public async Task<AdminServiceResult<AdminRoleDescriptor>> CreateRoleAsync(CreateAdminRoleInput? request, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return AdminServiceResult<AdminRoleDescriptor>.ValidationError("role", Resources.Localization.API.invalid_value);
        }

        try
        {
            AdminRoleDescriptor role = await accessStore.CreateRoleAsync(request, actor, correlationId, cancellationToken);
            return AdminServiceResult<AdminRoleDescriptor>.Ok(role, $"/access/roles/{Uri.EscapeDataString(role.Id)}");
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminRoleDescriptor>(exception);
        }
    }

    public async Task<AdminServiceResult<AdminRoleDescriptor>> UpdateRoleAsync(string id, UpdateAdminRoleInput? request, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return AdminServiceResult<AdminRoleDescriptor>.ValidationError("role", Resources.Localization.API.invalid_value);
        }

        try
        {
            AdminRoleDescriptor role = await accessStore.UpdateRoleAsync(id, request, actor, correlationId, cancellationToken);
            return AdminServiceResult<AdminRoleDescriptor>.Ok(role);
        }
        catch (AccessStoreException exception)
        {
            return AccessError<AdminRoleDescriptor>(exception);
        }
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteRoleAsync(string id, long? revision, AdminActor actor, string? correlationId, CancellationToken cancellationToken)
    {
        try
        {
            await accessStore.DeleteRoleAsync(id, revision, actor, correlationId, cancellationToken);
            return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
        }
        catch (AccessStoreException exception)
        {
            return AccessError<DeletedResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<IReadOnlyList<AuditEventResponse>>> ListAuditsAsync(int limit, long? before, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 100)
        {
            return AdminServiceResult<IReadOnlyList<AuditEventResponse>>.ValidationError("limit", Resources.Localization.API.invalid_value);
        }

        if (before is <= 0)
        {
            return AdminServiceResult<IReadOnlyList<AuditEventResponse>>.ValidationError("before", Resources.Localization.API.invalid_value);
        }

        return AdminServiceResult<IReadOnlyList<AuditEventResponse>>.Ok(await auditWriter.ListAsync(limit, before, cancellationToken));
    }

    private static AdminServiceResult<T> AccessError<T>(AccessStoreException exception)
    {
        return exception.Kind switch
        {
            AccessStoreErrorKind.Validation => AdminServiceResult<T>.ValidationError("user", exception.Message),
            AccessStoreErrorKind.Conflict => AdminServiceResult<T>.Fail(exception.Message, ResponseCode.Conflict, StatusCodes.Status409Conflict),
            AccessStoreErrorKind.NotFound => AdminServiceResult<T>.NotFound(),
            AccessStoreErrorKind.Forbidden => AdminServiceResult<T>.Fail(exception.Message, ResponseCode.Forbidden, StatusCodes.Status403Forbidden),
            _ => AdminServiceResult<T>.Fail(Resources.Localization.API.internal_error, ResponseCode.InternalError, StatusCodes.Status500InternalServerError),
        };
    }
}

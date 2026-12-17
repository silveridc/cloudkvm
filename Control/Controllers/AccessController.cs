using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.Authorization;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin")]
public sealed class AccessController(AdminAccessService accessService) : AdminControllerBase
{
    [HttpPost("auth/login")]
    [AllowAnonymous]
    [ProducesResponseType<Response<LoginResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest? request, CancellationToken cancellationToken)
    {
        AdminServiceResult<LoginResponse> result = await accessService.LoginAsync(request, Correlation(), cancellationToken);
        if (result.IsSuccess)
        {
            Response.Headers.CacheControl = "no-store";
            Response.Headers.Pragma = "no-cache";
        }

        return FromResult(result);
    }

    [HttpGet("auth/me")]
    [AdminSelfService]
    [ProducesResponseType<Response<CurrentAdminResponse>>(StatusCodes.Status200OK)]
    public IActionResult Me()
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(accessService.Me(Actor(), AdminIdentity.GetExpiresAt(HttpContext)));
    }

    [HttpPost("auth/logout")]
    [AdminSelfService]
    [ProducesResponseType<Response<object>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        return FromResult(await accessService.LogoutAsync(AdminIdentity.GetSessionHash(HttpContext), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("access/users")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<IReadOnlyList<AdminUserResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListUsers(CancellationToken cancellationToken)
    {
        return FromResult(await accessService.ListUsersAsync(cancellationToken));
    }

    [HttpGet("access/users/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminUserResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUser(string id, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.GetUserAsync(id, cancellationToken));
    }

    [HttpPost("access/users")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminUserResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateUser(CreateAdminUserInput? request, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.CreateUserAsync(request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("access/users/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminUserResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateUser(string id, UpdateAdminUserInput? request, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.UpdateUserAsync(id, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("access/users/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteUser(string id, [FromQuery] long? revision, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.DeleteUserAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("access/permissions")]
    [AdminSelfService]
    [ProducesResponseType<Response<AccessPermissionsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Permissions(CancellationToken cancellationToken)
    {
        return FromResult(await accessService.GetPermissionsAsync(Actor(), cancellationToken));
    }

    [HttpGet("access/roles")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<IReadOnlyList<AdminRoleDescriptor>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRoles(CancellationToken cancellationToken)
    {
        return FromResult(await accessService.ListRolesAsync(cancellationToken));
    }

    [HttpGet("access/roles/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminRoleDescriptor>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRole(string id, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.GetRoleAsync(id, cancellationToken));
    }

    [HttpPost("access/roles")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminRoleDescriptor>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateRole(CreateAdminRoleInput? request, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.CreateRoleAsync(request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("access/roles/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<AdminRoleDescriptor>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateRole(string id, UpdateAdminRoleInput? request, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.UpdateRoleAsync(id, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("access/roles/{id}")]
    [AdminPermission("access.manage")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteRole(string id, [FromQuery] long? revision, CancellationToken cancellationToken)
    {
        return FromResult(await accessService.DeleteRoleAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("audits")]
    [AdminPermission("audit.read")]
    [ProducesResponseType<Response<IReadOnlyList<AuditEventResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAudit([FromQuery] int limit = 50, [FromQuery] long? before = null, CancellationToken cancellationToken = default)
    {
        return FromResult(await accessService.ListAuditsAsync(limit, before, cancellationToken));
    }
}

public sealed record LoginRequest(string? UserName, string? Password);

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt, AdminActor Actor);

public sealed record CurrentAdminResponse(AdminActor Actor, DateTimeOffset? ExpiresAt = null);

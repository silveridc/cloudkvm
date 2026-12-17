using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Control.Security;

public sealed class AdminPermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

public sealed class AdminPermissionAuthorizationHandler : AuthorizationHandler<AdminPermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminPermissionRequirement requirement)
    {
        HttpContext? httpContext = context.Resource switch
        {
            HttpContext http => http,
            AuthorizationFilterContext filter => filter.HttpContext,
            _ => null,
        };
        if (httpContext is null)
        {
            return Task.CompletedTask;
        }

        string? node = httpContext.Request.RouteValues["node"]?.ToString();
        if (httpContext.Request.RouteValues.ContainsKey("node") && string.IsNullOrWhiteSpace(node))
        {
            return Task.CompletedTask;
        }

        if (AdminIdentity.Get(httpContext)?.Can(requirement.Permission, node) == true)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public sealed class AdminSuperAdminRequirement : IAuthorizationRequirement
{
}

public sealed class AdminSuperAdminAuthorizationHandler : AuthorizationHandler<AdminSuperAdminRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminSuperAdminRequirement requirement)
    {
        HttpContext? httpContext = context.Resource switch
        {
            HttpContext http => http,
            AuthorizationFilterContext filter => filter.HttpContext,
            _ => null,
        };
        if (httpContext is null)
        {
            return Task.CompletedTask;
        }

        string? node = httpContext.Request.RouteValues["node"]?.ToString();
        if (httpContext.Request.RouteValues.ContainsKey("node") && string.IsNullOrWhiteSpace(node))
        {
            return Task.CompletedTask;
        }

        if (AdminIdentity.Get(httpContext)?.IsSuperAdministrator == true)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public sealed class AdminAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public override Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (policyName == AdminSuperAdminPolicy.Name)
        {
            AuthorizationPolicy policy = new AuthorizationPolicyBuilder(AdminAuthenticationDefaults.Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminSuperAdminRequirement())
                .Build();
            return Task.FromResult<AuthorizationPolicy?>(policy);
        }

        if (policyName.StartsWith(AdminPermissionPolicy.Prefix, StringComparison.Ordinal))
        {
            string permission = policyName[AdminPermissionPolicy.Prefix.Length..];
            AuthorizationPolicy policy = new AuthorizationPolicyBuilder(AdminAuthenticationDefaults.Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminPermissionRequirement(permission))
                .Build();
            return Task.FromResult<AuthorizationPolicy?>(policy);
        }

        return base.GetPolicyAsync(policyName);
    }
}

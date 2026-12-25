using Control.Resources;
using Control.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Control.Middlewares;

public sealed class AdminRequestGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, INodeRegistry nodes)
    {
        if (!AdminApiPath.IsAdminApiPath(context.Request.Path))
        {
            await next(context);
            return;
        }

        Endpoint? endpoint = context.GetEndpoint();
        if (endpoint is null)
        {
            await next(context);
            return;
        }

        bool isControllerAction = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null;
        bool hasAuthMetadata = endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
            || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        if (!isControllerAction && !hasAuthMetadata)
        {
            await next(context);
            return;
        }

        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        if (AdminIdentity.Get(context) is null)
        {
            await Response.WriteAsync(
                context,
                Resources.Localization.API.admin_authentication_failed,
                ResponseCode.Unauthorized,
                StatusCodes.Status401Unauthorized,
                headers => headers.WWWAuthenticate = AdminAuthenticationDefaults.Scheme);
            return;
        }

        bool hasPermission = endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>().Count > 0;
        bool isSelfService = endpoint.Metadata.GetMetadata<AdminSelfServiceAttribute>() is not null;
        bool isSuperAdmin = endpoint.Metadata.GetMetadata<AdminSuperAdminAttribute>() is not null;
        if (!hasPermission && !isSelfService && !isSuperAdmin)
        {
            await Response.WriteAsync(context, "Permission denied.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
            return;
        }

        string? nodeName = context.Request.RouteValues["node"]?.ToString();
        if (IsMutation(context.Request.Method) && !IsMetadataOnly(context, endpoint) && nodeName is not null
            && nodes.TryGetNode(nodeName, out NodeConnection? connection) && connection?.Maintenance == true)
        {
            await Response.WriteAsync(context, "Node is in maintenance mode and is not accepting host changes.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        await next(context);
    }

    private static bool IsMetadataOnly(HttpContext context, Endpoint endpoint)
    {
        return HttpMethods.IsPut(context.Request.Method)
            && endpoint.Metadata.GetMetadata<ManagementMetadataOnlyAttribute>() is not null
            && AdminApiPath.IsMetadataOnlyPath(context.Request.Path)
            && endpoint.Metadata.GetOrderedMetadata<AdminPermissionAttribute>().Any(attribute => attribute.Permission == "vm.metadata.write");
    }

    private static bool IsMutation(string method)
    {
        return HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Control.Security;

/// <summary>Declares permissions for exact CLR actions; unlisted actions retain the default deny behavior.</summary>
public sealed class AdminEndpointPermissionConvention : IApplicationModelConvention
{
    private readonly IReadOnlyDictionary<(Type Controller, string Action), string> _declarations;

    public AdminEndpointPermissionConvention()
        : this(AdminEndpointPermissionCatalog.CreateDefault())
    {
    }

    public AdminEndpointPermissionConvention(AdminEndpointPermissionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _declarations = catalog.Snapshot();
    }

    public void Apply(ApplicationModel application)
    {
        foreach (((Type controllerType, string methodName), string permission) in _declarations)
        {
            ControllerModel[] controllers = application.Controllers.Where(controller => controller.ControllerType.AsType() == controllerType).ToArray();
            ActionModel[] actions = controllers.SelectMany(controller => controller.Actions)
                .Where(action => string.Equals(action.ActionMethod.Name, methodName, StringComparison.Ordinal)).ToArray();
            if (controllers.Length != 1 || actions.Length != 1 || actions[0].Selectors.Count == 0)
            {
                throw new InvalidOperationException($"Administrator permission declaration must resolve to exactly one MVC action: {controllerType.FullName}.{methodName}.");
            }

            ActionModel action = actions[0];
            object[] metadata = [.. controllers[0].Attributes, .. action.Attributes, .. action.Selectors.SelectMany(selector => selector.EndpointMetadata)];
            if (metadata.OfType<IAllowAnonymous>().Any())
            {
                throw new InvalidOperationException($"Administrator permission cannot protect an anonymous action: {controllerType.Name}.{methodName}.");
            }

            if (metadata.OfType<AdminPermissionAttribute>().Any(attribute => attribute.Permission != permission))
            {
                throw new InvalidOperationException($"Conflicting administrator permission metadata for {controllerType.Name}.{methodName}.");
            }

            // AuthorizationMiddleware and the default guard consume the same endpoint metadata.
            foreach (SelectorModel selector in action.Selectors)
            {
                if (!selector.EndpointMetadata.OfType<AdminPermissionAttribute>().Any(attribute => attribute.Permission == permission))
                {
                    selector.EndpointMetadata.Add(new AdminPermissionAttribute(permission));
                }
            }
        }
    }
}

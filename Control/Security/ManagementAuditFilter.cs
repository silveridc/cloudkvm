using Control.Model.Requests;
using Control.Model.Response;
using Control.Services;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Text.Json;
using ApiResponse = Control.Model.Response.Response;

namespace Control.Security;

// Only direct host mutations are handled here; queued and directory mutations own their audit events.
public sealed class ManagementAuditFilter(AuditWriter auditWriter, ILogger<ManagementAuditFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        string? action = GetAction(context.HttpContext.Request, context.RouteData.Values);
        if (action is null)
        {
            await next();
            return;
        }

        AdminActor? actor = AdminIdentity.Get(context.HttpContext);
        if (actor is null)
        {
            context.Result = ApiResponse.Result(ResponseCode.Forbidden, "Permission denied.", StatusCodes.Status403Forbidden);
            return;
        }

        string? node = context.RouteData.Values["node"]?.ToString();
        string? name = context.RouteData.Values["name"]?.ToString();
        string target = OperationAuditMetadata.Target(node, name);
        string correlation = OperationAuditMetadata.Correlation(context.HttpContext.TraceIdentifier);
        AuditEntry entry = new(actor.Id, actor.UserName, action, target, "started", node, CorrelationId: correlation);
        try
        {
            await auditWriter.WriteAsync(entry, context.HttpContext.RequestAborted);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to record audit start for {Action} on {Target}; host mutation was not started.", action, target);
            context.Result = ApiResponse.Result(ResponseCode.ServiceUnavailable, "Audit storage is unavailable.", StatusCodes.Status503ServiceUnavailable);
            return;
        }

        ActionExecutedContext executed;
        try
        {
            executed = await next();
        }
        catch
        {
            await CompleteSafelyAsync(entry with { Outcome = "failed" });
            throw;
        }

        string outcome = Outcome(executed, context, out string? changes);
        await CompleteSafelyAsync(entry with { Outcome = outcome, Changes = changes });
    }

    private async Task CompleteSafelyAsync(AuditEntry entry)
    {
        try
        {
            // The host result already exists; audit failure must not rewrite it or invite a duplicate mutation.
            await auditWriter.WriteAsync(entry, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to record audit completion for {Action} on {Target}; the host outcome remains {Outcome}.", entry.Action, entry.Target, entry.Outcome);
        }
    }

    private static string? GetAction(HttpRequest request, Microsoft.AspNetCore.Routing.RouteValueDictionary values)
    {
        if (!AdminApiPath.IsAdminClusterPath(request.Path) || !values.ContainsKey("node") || !values.ContainsKey("name"))
        {
            return null;
        }

        string path = request.Path.Value?.TrimEnd('/') ?? string.Empty;
        if (HttpMethods.IsPut(request.Method) && path.EndsWith("/config", StringComparison.OrdinalIgnoreCase))
        {
            return "vm.config.update";
        }

        if (HttpMethods.IsPut(request.Method) && path.EndsWith("/disk", StringComparison.OrdinalIgnoreCase))
        {
            return "vm.disk.resize";
        }

        if (HttpMethods.IsPut(request.Method) && path.EndsWith("/policy", StringComparison.OrdinalIgnoreCase))
        {
            return "vm.policy.update";
        }

        if (HttpMethods.IsPut(request.Method) && path.EndsWith("/limits", StringComparison.OrdinalIgnoreCase))
        {
            return "vm.limits.update";
        }

        return HttpMethods.IsPost(request.Method) && path.EndsWith("/consoles", StringComparison.OrdinalIgnoreCase) ? "vm.console" : null;
    }

    private static string Outcome(ActionExecutedContext executed, ActionExecutingContext executing, out string? changes)
    {
        changes = null;
        if (executed.Exception is not null || executed.Canceled)
        {
            return "failed";
        }

        int statusCode = executed.Result switch
        {
            JsonResult json => json.StatusCode ?? StatusCodes.Status200OK,
            ObjectResult result => result.StatusCode ?? StatusCodes.Status200OK,
            StatusCodeResult result => result.StatusCode,
            _ => executed.HttpContext.Response.StatusCode,
        };
        if (statusCode is < 200 or >= 300)
        {
            return "failed";
        }

        if (executed.Result is JsonResult { Value: Response<UpdateVirtualMachineConfigResponse> envelope } && envelope.Data is { } config)
        {
            bool liveRequested = executing.ActionArguments.Values.OfType<UpdateVirtualMachineConfigRequest>().Any(request => request.ApplyLive);
            changes = JsonSerializer.Serialize(new ConfigUpdateAuditPayload(config.PersistentApplied, config.LiveApplied, liveRequested), OperationAuditMetadata.Json);
            if (!config.PersistentApplied)
            {
                return "failed";
            }

            return liveRequested && !config.LiveApplied ? "partial" : "succeeded";
        }

        if (executed.Result is JsonResult { Value: Response<VmResourceLimitsUpdateResponse> limitsEnvelope } && limitsEnvelope.Data is { } limits)
        {
            bool liveRequested = executing.ActionArguments.Values.OfType<VmResourceLimitsUpdateRequest>().Any(request => request.ApplyLive);
            changes = JsonSerializer.Serialize(new ConfigUpdateAuditPayload(limits.PersistentApplied, limits.LiveApplied, liveRequested), OperationAuditMetadata.Json);
            return !limits.PersistentApplied ? "failed" : liveRequested && !limits.LiveApplied ? "partial" : "succeeded";
        }

        return "succeeded";
    }

    private sealed record ConfigUpdateAuditPayload(bool PersistentApplied, bool LiveApplied, bool LiveRequested);
}

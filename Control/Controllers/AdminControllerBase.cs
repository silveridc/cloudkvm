using Control.Model;
using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.Authorization;
using ApiResponse = Control.Model.Response.Response;

namespace Control.Controllers;

[Authorize(AuthenticationSchemes = AdminAuthenticationDefaults.Scheme)]
public abstract class AdminControllerBase : ControllerBase
{
    protected AdminActor Actor()
    {
        return AdminIdentity.Require(HttpContext);
    }

    protected AdminActor? CurrentActor()
    {
        return HttpContext is { } context ? AdminIdentity.Get(context) : null;
    }

    protected string Correlation()
    {
        return HttpContext?.TraceIdentifier ?? string.Empty;
    }

    protected string? IdempotencyKey()
    {
        return Request?.Headers["Idempotency-Key"].ToString();
    }

    private string ApiVersionPrefix()
    {
        ApiVersion? version = null;
        if (HttpContext?.RequestServices is not null)
        {
            try
            {
                version = HttpContext.RequestedApiVersion;
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return $"/api/v{version?.MajorVersion ?? 1}/admin";
    }

    protected IActionResult FromResult<T>(AdminServiceResult<T> result)
    {
        if (result.ProvisioningIntentId is not null && Response is not null)
        {
            Response.Headers["X-KvmControl-Provisioning-Intent"] = result.ProvisioningIntentId;
        }

        if (!result.IsSuccess)
        {
            return result.ErrorResult!;
        }

        if (result.LocationSuffix is not null && Response is not null)
        {
            Response.Headers.Location = $"{ApiVersionPrefix()}{result.LocationSuffix}";
        }

        if (result.Operation is not null)
        {
            return _acceptedOperation(result.Operation, result.ProvisioningIntentId);
        }

        return ApiResponse.Result(ResponseCode.Success, result.Data!);
    }

    protected static IActionResult FromResult(AdminServiceResult result)
    {
        return result.IsSuccess ? ApiResponse.Result() : result.ErrorResult!;
    }

    private JsonResult _acceptedOperation(ControlOperation operation, string? provisioningIntentId = null)
    {
        if (Response is not null)
        {
            Response.Headers.Location = $"{ApiVersionPrefix()}/clusters/{Uri.EscapeDataString(operation.Node)}/operations/{operation.Id}";
        }

        OperationEvidence evidence = new(null, CurrentActor(), operation.Node);
        lock (operation)
        {
            return ApiResponse.Result(
                ResponseCode.Success,
                new OperationResponse(
                    operation.Id,
                    operation.Type,
                    operation.Node,
                    operation.Status,
                    evidence.Result(operation),
                    OperationTimeline.Code(operation),
                    OperationTimeline.Error(operation),
                    operation.CreatedAt,
                    operation.CompletedAt,
                    operation.Actor,
                    operation.Target,
                    operation.StartedAt)
                {
                    ProvisioningIntentId = provisioningIntentId,
                },
                Resources.Localization.API.operation_accepted,
                StatusCodes.Status202Accepted);
        }
    }
}

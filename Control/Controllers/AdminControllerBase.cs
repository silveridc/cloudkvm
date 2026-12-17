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

    protected string ApiVersionPrefix()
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
            return AcceptedOperation(result.Operation, result.ProvisioningIntentId);
        }

        return Success(result.Data!);
    }

    protected IActionResult FromResult(AdminServiceResult result)
    {
        return result.IsSuccess ? Success() : result.ErrorResult!;
    }

    protected void WriteVncCookie(VncTicketCreation ticket)
    {
        Response.Cookies.Append("kvm-console-ticket", ticket.Token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Expires = ticket.ExpiresAt,
            Path = "/api/v1/consoles",
        });
    }

    protected JsonResult AcceptedOperation(ControlOperation operation, string? provisioningIntentId = null)
    {
        if (Response is not null)
        {
            Response.Headers.Location = $"{ApiVersionPrefix()}/clusters/{Uri.EscapeDataString(operation.Node)}/operations/{operation.Id}";
        }

        OperationEvidence evidence = new(null, CurrentActor(), operation.Node);
        lock (operation)
        {
            return ApiResponse.Success(
                Resources.Localization.API.operation_accepted,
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
                StatusCodes.Status202Accepted);
        }
    }

    protected static JsonResult Success<T>(T data, int httpStatusCode = StatusCodes.Status200OK)
    {
        return ApiResponse.Success(Resources.Localization.API.success_message, data, httpStatusCode);
    }

    protected static JsonResult Success(int httpStatusCode = StatusCodes.Status200OK)
    {
        return ApiResponse.Success(Resources.Localization.API.success_message, httpStatusCode);
    }
}

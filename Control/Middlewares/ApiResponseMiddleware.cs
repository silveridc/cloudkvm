using Control.Resources;

namespace Control.Middlewares;

public sealed class ApiResponseMiddleware(RequestDelegate next, ILogger<ApiResponseMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ResourceException exception) when (!context.Response.HasStarted)
        {
            ResponseCode code = exception.StatusCode switch
            {
                StatusCodes.Status404NotFound => ResponseCode.NotFound,
                StatusCodes.Status409Conflict => ResponseCode.Conflict,
                StatusCodes.Status403Forbidden => ResponseCode.Forbidden,
                StatusCodes.Status503ServiceUnavailable => ResponseCode.ServiceUnavailable,
                _ => ResponseCode.RequestError,
            };
            await Response.WriteAsync(context, exception.Message, code, exception.StatusCode);
            return;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = 499;
            return;
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            logger.LogError(exception, "Unhandled HTTP request error.");
            await Response.WriteAsync(context, Resources.Localization.API.internal_error, ResponseCode.InternalError, StatusCodes.Status500InternalServerError);
            return;
        }

        if (context.Response.HasStarted || context.WebSockets.IsWebSocketRequest)
        {
            return;
        }

        if (context.Response.StatusCode == StatusCodes.Status404NotFound)
        {
            await Response.WriteAsync(context, Resources.Localization.API.resource_not_found, ResponseCode.NotFound, StatusCodes.Status404NotFound);
        }
        else if (context.Response.StatusCode == StatusCodes.Status405MethodNotAllowed)
        {
            await Response.WriteAsync(context, Resources.Localization.API.method_not_allowed, ResponseCode.RequestError, StatusCodes.Status405MethodNotAllowed);
        }
    }
}

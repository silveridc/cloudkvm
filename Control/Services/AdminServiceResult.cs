using Control.Model;
using Control.Resources;
using Control.Services;
using Grpc.Core;
using ApiResponse = Control.Model.Response.Response;

namespace Control.Services;

public sealed class AdminServiceResult
{
    private AdminServiceResult(bool isSuccess, JsonResult? errorResult)
    {
        IsSuccess = isSuccess;
        ErrorResult = errorResult;
    }

    public bool IsSuccess { get; }

    public JsonResult? ErrorResult { get; }

    public static AdminServiceResult Ok()
    {
        return new(true, null);
    }

    public static AdminServiceResult Fail(string message, ResponseCode code, int httpStatusCode)
    {
        return new(false, ApiResponse.Result(code, message, httpStatusCode));
    }

    public static AdminServiceResult ValidationError(string field, string message)
    {
        return new(false, ApiResponse.Result(
            ResponseCode.RequestError,
            new ValidationErrorResponse(new Dictionary<string, string[]> { [field] = [message] }),
            Resources.Localization.API.request_error,
            StatusCodes.Status400BadRequest));
    }

    public static AdminServiceResult NotFound()
    {
        return new(false, ApiResponse.Result(ResponseCode.NotFound, Resources.Localization.API.resource_not_found, StatusCodes.Status404NotFound));
    }
}

public sealed class AdminServiceResult<T>
{
    private AdminServiceResult(
        bool isSuccess,
        T? data,
        string? locationSuffix,
        ControlOperation? operation,
        string? provisioningIntentId,
        JsonResult? errorResult)
    {
        IsSuccess = isSuccess;
        Data = data;
        LocationSuffix = locationSuffix;
        Operation = operation;
        ProvisioningIntentId = provisioningIntentId;
        ErrorResult = errorResult;
    }

    public bool IsSuccess { get; }

    public T? Data { get; }

    public string? LocationSuffix { get; }

    public ControlOperation? Operation { get; }

    public string? ProvisioningIntentId { get; }

    public JsonResult? ErrorResult { get; }

    public static AdminServiceResult<T> Ok(T data, string? locationSuffix = null)
    {
        return new(true, data, locationSuffix, null, null, null);
    }

    public static AdminServiceResult<OperationResponse> Accepted(ControlOperation operation, string? provisioningIntentId = null)
    {
        return new(true, default, null, operation, provisioningIntentId, null);
    }

    public static AdminServiceResult<T> Fail(string message, ResponseCode code, int httpStatusCode)
    {
        return new(false, default, null, null, null, ApiResponse.Result(code, message, httpStatusCode));
    }

    public static AdminServiceResult<T> Fail(string message, object? detail, ResponseCode code, int httpStatusCode, string? provisioningIntentId = null)
    {
        return new(false, default, null, null, provisioningIntentId, ApiResponse.Result(code, detail, message, httpStatusCode));
    }

    public static AdminServiceResult<T> NotFound(object? detail = null)
    {
        return detail is null
            ? new(false, default, null, null, null, ApiResponse.Result(ResponseCode.NotFound, Resources.Localization.API.resource_not_found, StatusCodes.Status404NotFound))
            : new(false, default, null, null, null, ApiResponse.Result(ResponseCode.NotFound, detail, Resources.Localization.API.resource_not_found, StatusCodes.Status404NotFound));
    }

    public static AdminServiceResult<T> ValidationError(string field, string message)
    {
        return new(false, default, null, null, null, ApiResponse.Result(
            ResponseCode.RequestError,
            new ValidationErrorResponse(new Dictionary<string, string[]> { [field] = [message] }),
            Resources.Localization.API.request_error,
            StatusCodes.Status400BadRequest));
    }

    public static AdminServiceResult<T> ClusterError(RpcException exception)
    {
        return new(false, default, null, null, null, ApiResponse.Result(
            ResponseCode.InternalError,
            new GrpcErrorResponse(exception.StatusCode.ToString(), Resources.Localization.API.cluster_request_failed),
            Resources.Localization.API.cluster_request_failed,
            StatusCodes.Status502BadGateway));
    }

    public static AdminServiceResult<T> ResourceError(ResourceException exception)
    {
        ResponseCode code = exception.StatusCode switch
        {
            StatusCodes.Status400BadRequest => ResponseCode.RequestError,
            StatusCodes.Status403Forbidden => ResponseCode.Forbidden,
            StatusCodes.Status404NotFound => ResponseCode.NotFound,
            StatusCodes.Status409Conflict => ResponseCode.Conflict,
            StatusCodes.Status503ServiceUnavailable => ResponseCode.ServiceUnavailable,
            _ => ResponseCode.InternalError,
        };
        return Fail(exception.Message, code, exception.StatusCode);
    }
}

public sealed record VncConsoleSessionResult(VncConsoleResponse Console, VncTicketCreation Ticket);

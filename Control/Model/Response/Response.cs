using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Model.Response;

public sealed class Response<T>(int status, string message, T? data = default)
{
    public int Status { get; set; } = status;

    public string Message { get; set; } = message;

    // Keep the data field in JSON even when its value is null.
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public T? Data { get; set; } = data;

    // Unix seconds, not milliseconds.
    public long Time { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

public static class Response
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task WriteAsync(HttpContext context, string message, ResponseCode status, int httpStatusCode, Action<IHeaderDictionary>? configureHeaders = null)
    {
        context.Response.Clear();
        context.Response.StatusCode = httpStatusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        configureHeaders?.Invoke(context.Response.Headers);
        await context.Response.WriteAsJsonAsync(new Response<object?>((int)status, message), _jsonOptions);
    }

    // Specify T for string or integer payloads to distinguish the message and status overloads.
    public static JsonResult Success<T>(T data, int httpStatusCode = StatusCodes.Status200OK)
    {
        return Success(Resources.Localization.API.success_message, data, httpStatusCode);
    }

    public static JsonResult Success(int httpStatusCode = StatusCodes.Status200OK)
    {
        return Success(Resources.Localization.API.success_message, httpStatusCode);
    }

    public static JsonResult Success<T>(string message, T data, int httpStatusCode = StatusCodes.Status200OK)
    {
        return new JsonResult(new Response<T>((int)ResponseCode.Success, message, data)) { StatusCode = httpStatusCode };
    }

    public static JsonResult Success(string message, int httpStatusCode = StatusCodes.Status200OK)
    {
        return new JsonResult(new Response<object?>((int)ResponseCode.Success, message)) { StatusCode = httpStatusCode };
    }

    public static JsonResult Fail(string message, ResponseCode status, int httpStatusCode)
    {
        return new JsonResult(new Response<object?>((int)status, message)) { StatusCode = httpStatusCode };
    }

    public static JsonResult Fail<T>(string message, T data, ResponseCode status, int httpStatusCode)
    {
        return new JsonResult(new Response<T>((int)status, message, data)) { StatusCode = httpStatusCode };
    }
}

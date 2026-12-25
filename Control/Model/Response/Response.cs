using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Model.Response;

public sealed class Response<T>(int code, string message, T? data = default)
{
    public int Code { get; set; } = code;

    public string Message { get; set; } = message;

    // Always emit the data field, serializing empty/null payloads as {}.
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    [JsonConverter(typeof(NullToEmptyObjectConverterFactory))]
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

    public static async Task WriteAsync(
        HttpContext context,
        string message,
        ResponseCode returnCode,
        int httpStatusCode,
        Action<IHeaderDictionary>? configureHeaders = null)
    {
        context.Response.Clear();
        context.Response.StatusCode = httpStatusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        configureHeaders?.Invoke(context.Response.Headers);
        await context.Response.WriteAsJsonAsync(new Response<object?>((int)returnCode, message), _jsonOptions);
    }

    public static JsonResult Result(
        ResponseCode returnCode = ResponseCode.Success,
        string? message = null,
        int httpStatusCode = StatusCodes.Status200OK)
    {
        return Result<object?>(returnCode, null, message, httpStatusCode);
    }

    public static JsonResult Result<T>(
        ResponseCode returnCode,
        T? data,
        string? message = null,
        int httpStatusCode = StatusCodes.Status200OK)
    {
        string resolvedMessage = message ?? (returnCode == ResponseCode.Success
            ? Resources.Localization.API.success_message
            : Resources.Localization.API.request_error);
        return new JsonResult(new Response<T>((int)returnCode, resolvedMessage, data)) { StatusCode = httpStatusCode };
    }
}

internal sealed class NullToEmptyObjectConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        return true;
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        Type converterType = typeof(NullToEmptyObjectConverter<>).MakeGenericType(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }
}

internal sealed class NullToEmptyObjectConverter<TValue> : JsonConverter<TValue>
{
    public override bool HandleNull => true;

    public override TValue? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return JsonSerializer.Deserialize<TValue>(ref reader, options);
    }

    public override void Write(Utf8JsonWriter writer, TValue value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
            return;
        }

        JsonSerializer.Serialize(writer, value, value.GetType(), options);
    }
}

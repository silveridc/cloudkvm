using Asp.Versioning;
using Control.Controllers;
using Control.Model;
using Control.Model.Response;
using Control.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using System.Globalization;
using System.Resources;
using System.Text.Json;
using System.Text.Json.Serialization;
using ApiResponse = Control.Model.Response.Response;

public static class AdminResponseRegressionTests
{
    private const string _intentHeader = "X-KvmControl-Provisioning-Intent";
    private static readonly ResourceManager _resources = new("Control.Resources.Localization.API", typeof(AdminControllerBase).Assembly);

    public static async Task RunAsync()
    {
        ServiceCollection registrations = new();
        registrations.AddLogging();
        registrations.AddControllers().AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });
        registrations.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        });
        await using ServiceProvider services = registrations.BuildServiceProvider();
        await VerifySuccessOverloadsAsync(services);
        await VerifyFromResultAsync(services);
        await VerifyVersionedResponsesAsync(services);
        await VerifyVncCookieAsync(services);
        Console.WriteLine("PASS admin responses: localized success overloads, typed and null data, error identity, accepted responses, versioned locations, intent headers and secure console cookie isolation.");
    }

    private static async Task VerifySuccessOverloadsAsync(IServiceProvider services)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (string culture in new[] { "zh-CN", "en-US" })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                string message = Localized("success_message");
                JsonElement empty = await ReadEnvelopeAsync(services, ApiResponse.Success(), StatusCodes.Status200OK, message);
                Check(empty.GetProperty("data").ValueKind == JsonValueKind.Null, "An empty success must retain an explicit null data field.");

                SuccessPayload payload = new("fixture-data", 7);
                JsonResult result = ApiResponse.Success(payload);
                Check(result.Value is Response<SuccessPayload> response && ReferenceEquals(response.Data, payload), "Inferred DTO success must retain the original typed data.");
                JsonElement dto = await ReadEnvelopeAsync(services, result, StatusCodes.Status200OK, message);
                Check(dto.GetProperty("data").GetProperty("name").GetString() == payload.Name && dto.GetProperty("data").GetProperty("count").GetInt32() == payload.Count, "DTO properties must retain their values and camelCase names.");

                JsonElement text = await ReadEnvelopeAsync(services, ApiResponse.Success<string>("fixture-text"), StatusCodes.Status200OK, message);
                Check(text.GetProperty("data").GetString() == "fixture-text", "Explicit string data must not become the response message.");
                JsonElement number = await ReadEnvelopeAsync(services, ApiResponse.Success<int>(StatusCodes.Status409Conflict), StatusCodes.Status200OK, message);
                Check(number.GetProperty("data").GetInt32() == StatusCodes.Status409Conflict, "Explicit integer data must not become the HTTP status code.");
                JsonElement nullable = await ReadEnvelopeAsync(services, ApiResponse.Success<string?>(null), StatusCodes.Status200OK, message);
                Check(nullable.GetProperty("data").ValueKind == JsonValueKind.Null, "An explicitly typed null must remain null data.");
                JsonElement nullableNumber = await ReadEnvelopeAsync(services, ApiResponse.Success<int?>(null), StatusCodes.Status200OK, message);
                Check(nullableNumber.GetProperty("data").ValueKind == JsonValueKind.Null, "A nullable value type must retain null data.");

                JsonElement customStatus = await ReadEnvelopeAsync(services, ApiResponse.Success(StatusCodes.Status201Created), StatusCodes.Status201Created, message);
                Check(customStatus.GetProperty("data").ValueKind == JsonValueKind.Null, "The non-generic integer overload must still select an HTTP status without data.");
                JsonElement customDataStatus = await ReadEnvelopeAsync(services, ApiResponse.Success(payload, StatusCodes.Status201Created), StatusCodes.Status201Created, message);
                Check(customDataStatus.GetProperty("data").GetProperty("count").GetInt32() == payload.Count, "An explicit HTTP status must not change generic success data.");

                JsonElement customMessage = await ReadEnvelopeAsync(services, ApiResponse.Success("Fixture custom message"), StatusCodes.Status200OK, "Fixture custom message");
                Check(customMessage.GetProperty("data").ValueKind == JsonValueKind.Null, "The existing string overload must still select a custom message without data.");
                JsonElement customMessageStatus = await ReadEnvelopeAsync(services, ApiResponse.Success("Fixture custom message", StatusCodes.Status201Created), StatusCodes.Status201Created, "Fixture custom message");
                Check(customMessageStatus.GetProperty("data").ValueKind == JsonValueKind.Null, "A custom message and integer status must not become string or integer data.");
                JsonElement customMessageData = await ReadEnvelopeAsync(services, ApiResponse.Success("Fixture custom message", payload), StatusCodes.Status200OK, "Fixture custom message");
                Check(customMessageData.GetProperty("data").GetProperty("name").GetString() == payload.Name, "Existing message and DTO calls must retain their overload.");
                JsonElement explicitText = await ReadEnvelopeAsync(services, ApiResponse.Success<string>("Fixture custom message", "fixture-text", StatusCodes.Status201Created), StatusCodes.Status201Created, "Fixture custom message");
                Check(explicitText.GetProperty("data").GetString() == "fixture-text", "Custom-message generic calls must preserve data and the requested status.");
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static async Task VerifyFromResultAsync(IServiceProvider services)
    {
        string message = Localized("success_message");
        ResponseController controller = CreateController(services);
        SuccessPayload payload = new("fixture-service-data", 11);
        JsonElement dto = await ReadEnvelopeAsync(services, controller.Map(AdminServiceResult<SuccessPayload>.Ok(payload)), StatusCodes.Status200OK, message, controller: controller);
        Check(dto.GetProperty("data").GetProperty("name").GetString() == payload.Name, "FromResult must preserve successful DTO data.");
        Check(!controller.Response.Headers.ContainsKey(HeaderNames.Location) && !controller.Response.Headers.ContainsKey(_intentHeader), "An ordinary success must not invent Location or provisioning intent headers.");

        JsonElement text = await ReadEnvelopeAsync(services, CreateController(services).Map(AdminServiceResult<string>.Ok("fixture-service-text")), StatusCodes.Status200OK, message);
        Check(text.GetProperty("data").GetString() == "fixture-service-text", "Generic FromResult must keep string data separate from custom messages.");
        JsonElement number = await ReadEnvelopeAsync(services, CreateController(services).Map(AdminServiceResult<int>.Ok(StatusCodes.Status409Conflict)), StatusCodes.Status200OK, message);
        Check(number.GetProperty("data").GetInt32() == StatusCodes.Status409Conflict, "Generic FromResult must keep integer data separate from HTTP status codes.");
        JsonElement nullable = await ReadEnvelopeAsync(services, CreateController(services).Map(AdminServiceResult<string?>.Ok(null)), StatusCodes.Status200OK, message);
        Check(nullable.GetProperty("data").ValueKind == JsonValueKind.Null, "Generic FromResult must preserve null data.");
        JsonElement empty = await ReadEnvelopeAsync(services, CreateController(services).Map(AdminServiceResult.Ok()), StatusCodes.Status200OK, message);
        Check(empty.GetProperty("data").ValueKind == JsonValueKind.Null, "Non-generic FromResult must return an empty success envelope.");

        AdminServiceResult failure = AdminServiceResult.Fail("Fixture denial", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        IActionResult failed = CreateController(services).Map(failure);
        Check(ReferenceEquals(failed, failure.ErrorResult), "A non-generic failure must return the original error result.");
        JsonElement denied = await ReadEnvelopeAsync(services, failed, StatusCodes.Status403Forbidden, "Fixture denial", ResponseCode.Forbidden);
        Check(denied.GetProperty("data").ValueKind == JsonValueKind.Null, "A non-generic failure must preserve null error data.");

        ResponseController failedController = CreateController(services);
        failedController.Response.Headers.Location = "/fixture-existing-location";
        AdminServiceResult<SuccessPayload> detailedFailure = AdminServiceResult<SuccessPayload>.Fail(
            "Fixture conflict",
            new { field = "name" },
            ResponseCode.Conflict,
            StatusCodes.Status409Conflict,
            "fixture-intent");
        IActionResult detailed = failedController.Map(detailedFailure);
        Check(ReferenceEquals(detailed, detailedFailure.ErrorResult), "A generic failure must return the original error result.");
        Check(failedController.Response.Headers[_intentHeader] == "fixture-intent", "The intent header must be written before returning a generic failure.");
        JsonElement conflict = await ReadEnvelopeAsync(services, detailed, StatusCodes.Status409Conflict, "Fixture conflict", ResponseCode.Conflict, failedController);
        Check(conflict.GetProperty("data").GetProperty("field").GetString() == "name", "A generic failure must retain structured error details.");
        Check(failedController.Response.Headers[_intentHeader] == "fixture-intent" && failedController.Response.Headers.Location == "/fixture-existing-location", "Executing an error must retain the intent header and existing Location.");
    }

    private static async Task VerifyVersionedResponsesAsync(IServiceProvider services)
    {
        (string? Raw, int Major)[] versions = [(null, 1), ("1", 1), ("1.0", 1), ("2", 2)];
        foreach ((string? raw, int major) in versions)
        {
            ResponseController controller = CreateController(services, raw);
            string prefix = $"/api/v{major}/admin";
            IApiVersioningFeature? feature = controller.HttpContext.Features.Get<IApiVersioningFeature>();
            Check(feature is not null && feature.RawRequestedApiVersion == raw, "The fixture must install the request API version feature.");
            if (raw is not null)
            {
                Check(controller.HttpContext.RequestedApiVersion is { } requested && requested.MajorVersion == major && (requested.MinorVersion ?? 0) == 0, "The request feature must resolve the supplied version, including an omitted minor version.");
            }

            ControlOperation operation = new(
                new string('a', 64),
                "fixture-key",
                "fixture-fingerprint",
                "vm.power",
                "node/a b",
                "fixture-owner");
            AdminServiceResult<OperationResponse> accepted = AdminServiceResult<OperationResponse>.Accepted(operation, "fixture-intent");
            JsonElement response = await ReadEnvelopeAsync(services, controller.Map(accepted), StatusCodes.Status202Accepted, Localized("operation_accepted"), controller: controller);
            JsonElement data = response.GetProperty("data");
            Check(data.GetProperty("id").GetString() == operation.Id && data.GetProperty("status").GetString() == "queued", "An accepted response must retain operation identity and its actual queued status.");
            Check(data.GetProperty("node").GetString() == operation.Node && data.GetProperty("type").GetString() == operation.Type, "An accepted response must retain the operation node and type.");
            Check(data.GetProperty("provisioningIntentId").GetString() == "fixture-intent" && controller.Response.Headers[_intentHeader] == "fixture-intent", "An accepted response must preserve the intent in its data and header.");
            Check(controller.Response.Headers.Location == $"{prefix}/clusters/node%2Fa%20b/operations/{operation.Id}", "Accepted Location must use the request version, escaped node segment and operation resource.");
            Check(!data.TryGetProperty("idempotencyKey", out _) && !data.TryGetProperty("fingerprint", out _) && !data.TryGetProperty("ownerId", out _), "An accepted response must exclude internal operation fields.");

            ResponseController withoutIntent = CreateController(services, raw);
            JsonElement ordinary = await ReadEnvelopeAsync(services, withoutIntent.Map(AdminServiceResult<OperationResponse>.Accepted(operation)), StatusCodes.Status202Accepted, Localized("operation_accepted"), controller: withoutIntent);
            Check(!withoutIntent.Response.Headers.ContainsKey(_intentHeader) && !ordinary.GetProperty("data").TryGetProperty("provisioningIntentId", out _), "An ordinary queued response must not invent a provisioning intent.");

            ResponseController located = CreateController(services, raw);
            SuccessPayload payload = new("fixture-resource", 1);
            JsonElement resource = await ReadEnvelopeAsync(services, located.Map(AdminServiceResult<SuccessPayload>.Ok(payload, "/resources/nodes/fixture-node")), StatusCodes.Status200OK, Localized("success_message"), controller: located);
            Check(located.Response.Headers.Location == $"{prefix}/resources/nodes/fixture-node", "A LocationSuffix must use the same request version prefix.");
            Check(resource.GetProperty("data").GetProperty("name").GetString() == payload.Name, "A resource Location must retain its successful data and HTTP 200 status.");
        }
    }

    private static async Task VerifyVncCookieAsync(IServiceProvider services)
    {
        ResponseController controller = CreateController(services);
        DateTimeOffset expires = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds());
        VncTicketCreation ticket = new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), expires);
        VncConsoleResponse console = new($"/noVNC/vnc.html#password={ticket.Password}", expires);
        VncConsoleProxy.WriteTicketCookie(controller.Response, ticket);
        JsonElement envelope = await ReadEnvelopeAsync(services, controller.Map(AdminServiceResult<VncConsoleResponse>.Ok(console)), StatusCodes.Status200OK, Localized("success_message"), controller: controller);
        Check(controller.Response.Headers.SetCookie.Count == 1, "Opening a console must issue exactly one ticket cookie.");
        if (!SetCookieHeaderValue.TryParse(controller.Response.Headers.SetCookie.ToString(), out SetCookieHeaderValue? cookie) || cookie is null)
        {
            throw new InvalidOperationException("The console ticket cookie must be a valid Set-Cookie header.");
        }

        Check(cookie.Name == "kvm-console-ticket" && cookie.Value == ticket.Token, "The console cookie must carry the one-use ticket.");
        Check(cookie.Secure && cookie.HttpOnly && cookie.SameSite == Microsoft.Net.Http.Headers.SameSiteMode.Strict, "The console cookie must remain Secure, HttpOnly and SameSite=Strict.");
        Check(cookie.Path == "/api/v1/consoles" && !cookie.Domain.HasValue && cookie.Expires == ticket.ExpiresAt, "The ticket cookie must retain its host scope, console-only path and expiry.");
        Check(!cookie.Value.ToString().Contains(ticket.Password, StringComparison.Ordinal), "The VNC password must not enter the ticket cookie.");
        JsonElement data = envelope.GetProperty("data");
        Check(data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).SequenceEqual(new[] { "expiresAt", "url" }), "Console response data must contain only the public URL and expiry.");
        Check(data.GetProperty("url").GetString() == console.Url && data.GetProperty("expiresAt").GetDateTimeOffset() == expires, "Writing the cookie must retain the console URL and expiry.");
        Check(!envelope.GetRawText().Contains(ticket.Token, StringComparison.Ordinal), "The one-use ticket must never enter the JSON response.");
    }

    private static ResponseController CreateController(IServiceProvider services, string? version = null)
    {
        DefaultHttpContext context = new() { RequestServices = services };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = $"/api/v{version ?? "1"}/admin/clusters/node-a/vms";
        ApiVersioningFeature feature = new(context);
        if (version is not null)
        {
            context.Request.RouteValues["version"] = version;
            feature.RouteParameter = "version";
            feature.RawRequestedApiVersion = version;
        }

        context.Features.Set<IApiVersioningFeature>(feature);
        return new ResponseController { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    private static async Task<JsonElement> ReadEnvelopeAsync(
        IServiceProvider services,
        IActionResult result,
        int httpStatusCode,
        string message,
        ResponseCode code = ResponseCode.Success,
        ResponseController? controller = null)
    {
        Check(result is JsonResult json && json.StatusCode == httpStatusCode, "The controller must retain the expected JsonResult HTTP status.");
        ResponseController fixture = controller ?? CreateController(services);
        await using MemoryStream body = new();
        fixture.Response.Body = body;
        await result.ExecuteResultAsync(fixture.ControllerContext);
        Check(fixture.Response.StatusCode == httpStatusCode, "Executing the result must preserve its HTTP status.");
        Check(fixture.Response.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true, "The result must retain its JSON content type.");
        body.Position = 0;
        using JsonDocument document = await JsonDocument.ParseAsync(body);
        JsonElement envelope = document.RootElement.Clone();
        Check(envelope.ValueKind == JsonValueKind.Object && envelope.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).SequenceEqual(new[] { "data", "message", "status", "time" }), "The response must retain exactly the four camelCase envelope properties.");
        Check(envelope.GetProperty("status").GetInt32() == (int)code && envelope.GetProperty("message").GetString() == message, "The response must retain its business code and selected message.");
        long time = envelope.GetProperty("time").GetInt64();
        Check(time > 0 && time <= DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "The response timestamp must remain Unix seconds rather than milliseconds.");
        return envelope;
    }

    private static string Localized(string key)
    {
        return _resources.GetString(key, CultureInfo.CurrentUICulture) ?? throw new InvalidOperationException("The response localization resource must exist.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record SuccessPayload(string Name, int Count);

    private sealed class ResponseController : AdminControllerBase
    {
        public IActionResult Map<T>(AdminServiceResult<T> result)
        {
            return FromResult(result);
        }

        public IActionResult Map(AdminServiceResult result)
        {
            return FromResult(result);
        }
    }
}

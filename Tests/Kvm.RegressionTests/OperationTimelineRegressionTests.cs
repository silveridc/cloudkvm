using Control.Controllers;
using Control.Model;
using Control.Model.Options;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;

public static class OperationTimelineRegressionTests
{
    public static async Task RunOperationTimelineRegressionTestsAsync()
    {
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationCache cache = new(memory, Options.Create(new CacheOptions { InstanceName = "timeline" }), new ControlInstance());
        IOptions<OperationOptions> options = Options.Create(new OperationOptions { WorkerCount = 1 });
        OperationQueue queue = new(cache, options);
        OperationsController controller = new(new OperationQueryService(queue));
        ControlOperation task = (await queue.EnqueueAsync(
            "private-key", "private-fingerprint", "vm.power", "node-a", _ => throw new InvalidOperationException("Should not execute"), default)).Operation!;
        OperationResponse queued = Data<OperationResponse>(await controller.Get("node-a", task.Id));
        Check(queued.Steps is [{ Stage: OperationStage.Queue, Status: OperationStatus.Queued, DurationMs: null }], "Only the open queue interval exists before admission.");
        using OperationWorker worker = new(queue, options, NullLogger<OperationWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await task.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(default);
        }

        OperationsController reader = new(new OperationQueryService(new OperationQueue(cache, options)));
        OperationResponse denied = Data<OperationResponse>(await reader.Get("node-a", task.Id));
        Check(
            denied.Steps is [{ Stage: OperationStage.Queue, Status: OperationStatus.Succeeded }, { Stage: OperationStage.Prepare, Status: OperationStatus.Failed, Error: not null }]
            && denied.Steps[0].CompletedAt == denied.StartedAt && denied.Steps[1].CompletedAt == denied.CompletedAt,
            "A worker denial must survive a fresh reader without a fabricated execution step.");
        Check(await reader.Get("node-b", task.Id) is JsonResult { StatusCode: 404 }, "A different node cannot read the log.");
        DateTimeOffset started = task.CreatedAt.AddMilliseconds(200);
        OperationCacheEntry snapshot = OperationCacheEntry.From(task) with
        {
            Status = OperationStatus.Aborted,
            Error = "private-detail",
            Result = JsonSerializer.SerializeToElement(new { diagnostic = "private-result" }),
            GrpcStatusCode = "private-code",
            StartedAt = started,
            CompletedAt = started.AddMinutes(8),
            Stages = [new(OperationStage.Prepare, started), new(OperationStage.Execute, started.AddMilliseconds(80))],
        };
        await cache.SetAsync(snapshot.ToOperation());
        OperationResponse interrupted = Data<OperationResponse>(await reader.Get("node-a", task.Id));
        Check(
            interrupted.Steps is [{ DurationMs: 200 }, { DurationMs: 80 }, { Status: OperationStatus.Aborted, DurationMs: null, CompletedAt: null }],
            "Observing a missing heartbeat cannot establish when host work stopped.");
        Check(!JsonSerializer.Serialize(interrupted).Contains("private-", StringComparison.Ordinal), "Free-form cache errors and private fields must stay out of the response.");
        await cache.SetAsync((snapshot with { Stages = null, StartedAt = null }).ToOperation());
        Check(Data<OperationResponse>(await reader.Get("node-a", task.Id)).Steps is [], "No synthetic stages for legacy records without a worker start.");
        ControlOperation restricted = (await cache.ReserveAsync("node-a", "vm.provision", "private-intent", "hash", default, target: "private-vm")).Operation!;
        await cache.SetAsync((OperationCacheEntry.From(restricted) with { CreatedAt = task.CreatedAt.AddMinutes(1) }).ToOperation());
        Check(await reader.Get("node-a", restricted.Id) is JsonResult { StatusCode: 404 }, "An unverified intent does not expose a task.");
        OperationPageResponse page = Data<OperationPageResponse>(await reader.Page("node-a", new OperationPageQuery { Limit = 1 }));
        Check(page.Items.Count == 1 && page.Items[0].Id == task.Id && !page.HasMore, "Invisible creations do not consume the visible page limit.");
        Check(await reader.Pending("node-a", after: "invalid") is JsonResult { StatusCode: 400 }, "Invalid continuation rejected before querying business records.");
        await VerifyIdempotentResponseFilteringAsync();
    }

    private static async Task VerifyIdempotentResponseFilteringAsync()
    {
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        OperationCache cache = new(memory, Options.Create(new CacheOptions { InstanceName = "retry-evidence" }), new ControlInstance());
        OperationQueue queue = new(cache, Options.Create(new OperationOptions()));
        OperationSubmissionService submission = new(queue);
        AdminActor actor = new("power-user", "power-user", "Power user", "custom:power", false, ["node-a"])
        {
            Permissions = ["vm.power", "operation.read"],
        };
        AdminActor readable = actor with { Permissions = ["vm.power", "operation.read", "vm.read"] };
        ChangeVirtualMachinePowerStateRequest request = new("start");
        AdminServiceResult<OperationResponse> accepted = await SubmitAsync();
        ControlOperation operation = accepted.Operation ?? throw new InvalidOperationException("Expected an accepted operation.");
        VirtualMachineResponse vm = new("vm-a", "fixture-uuid", 7, VirtualMachineState.Running, 2048, 2, true)
        {
            Metrics = new(0.5, 1024, 2, 2048),
            Metadata = new("private-display-name", "private-notes", 1),
            PrimaryIp = "private-address",
        };
        operation.Status = OperationStatus.Succeeded;
        operation.Result = vm;
        operation.Error = "private-cache-error";
        operation.CompletedAt = DateTimeOffset.UtcNow;
        OperationResponse live = await AcceptedResponseAsync(readable, accepted);
        Check(live.Result is VirtualMachineResponse { Metrics: null, Metadata: null, PrimaryIp: null }, "Live DTO results use the same safe projection as cached results.");
        Check(ReferenceEquals(operation.Result, vm) && vm.Metadata is not null && vm.Metrics is not null, "Projecting a response must not redact the original DTO in place.");

        Dictionary<string, JsonElement> payload = JsonSerializer.SerializeToElement(vm).EnumerateObject().ToDictionary(property => property.Name, property => property.Value);
        payload["Diagnostic"] = JsonSerializer.SerializeToElement("private-diagnostic");
        operation.Result = JsonSerializer.SerializeToElement(payload);
        await queue.SaveAsync(operation);
        string cached = JsonSerializer.Serialize(OperationCacheEntry.From((await cache.GetAsync(operation.Id))!));
        AdminServiceResult<OperationResponse> retry = await SubmitAsync();
        Check(retry.Operation is { Result: JsonElement } && retry.Operation.Id == operation.Id && !ReferenceEquals(retry.Operation, operation), "An identical request must reuse the terminal operation from the cache.");
        string originalRetry = JsonSerializer.Serialize(OperationCacheEntry.From(retry.Operation!));
        OperationResponse hidden = await AcceptedResponseAsync(actor, retry);
        Check(hidden.Result is null && hidden.Error is null && !actor.Can("vm.read", "node-a"), "A power-only retry must hide the result without gaining vm.read.");
        OperationResponse allowed = await AcceptedResponseAsync(readable, retry);
        VirtualMachineResponse expected = vm with { Metrics = null, Metadata = null, PrimaryIp = null };
        Check(allowed.Result is VirtualMachineResponse projected && projected == expected, "A readable retry returns only the safe VM DTO and preserves its public fields.");
        Check(!JsonSerializer.Serialize(allowed).Contains("private-", StringComparison.Ordinal), "Unknown cache fields, metadata, metrics, addresses and free-form errors must not leak.");
        Check((await AcceptedResponseAsync(readable with { Nodes = ["node-b"] }, retry)).Result is null, "Read permission outside the operation node cannot reveal the result.");
        await AcceptedResponseAsync(readable, AdminServiceResult<OperationResponse>.Accepted(retry.Operation!, "fixture-intent"));
        Check(originalRetry == JsonSerializer.Serialize(OperationCacheEntry.From(retry.Operation!)), "Filtering must leave the shared retry operation unchanged.");
        Check(cached == JsonSerializer.Serialize(OperationCacheEntry.From((await cache.GetAsync(operation.Id))!)), "Filtering must preserve the complete cached operation.");

        foreach (JsonElement unknown in new[]
        {
            JsonSerializer.SerializeToElement(new { diagnostic = "private-result" }),
            JsonSerializer.SerializeToElement("private-unexpected-shape"),
        })
        {
            operation.Result = unknown;
            await queue.SaveAsync(operation);
            Check((await AcceptedResponseAsync(readable, await SubmitAsync())).Result is null, "Unknown or incompatible cached result shapes must stay hidden even with vm.read.");
        }

        ControlOperation unknownType = (OperationCacheEntry.From(operation) with { Type = "future.operation", Result = JsonSerializer.SerializeToElement(vm) }).ToOperation();
        Check((await AcceptedResponseAsync(readable, AdminServiceResult<OperationResponse>.Accepted(unknownType))).Result is null, "An unknown operation type must not expose an otherwise recognized DTO.");
        operation.Status = OperationStatus.Failed;
        operation.Result = vm;
        operation.GrpcStatusCode = "PermissionDenied";
        await queue.SaveAsync(operation);
        OperationResponse failed = await AcceptedResponseAsync(readable, await SubmitAsync());
        Check(failed.Result is null && failed.GrpcStatusCode == "PermissionDenied" && failed.Error == "Permission denied.", "Failed retries expose only the known status code and safe error vocabulary.");
        operation.GrpcStatusCode = "private-code";
        await queue.SaveAsync(operation);
        OperationResponse invalidCode = await AcceptedResponseAsync(readable, await SubmitAsync());
        Check(invalidCode.GrpcStatusCode is null && invalidCode.Error == "The operation failed.", "Unknown cached codes and free-form errors must not enter retry responses.");
        ControlOperation preserved = (await cache.GetAsync(operation.Id))!;
        Check(preserved.Error == "private-cache-error" && preserved.GrpcStatusCode == "private-code" && preserved.Result is JsonElement, "Error filtering must retain the original cached evidence.");

        Task<AdminServiceResult<OperationResponse>> SubmitAsync()
        {
            return submission.EnqueueAsync(
                "vm.power",
                "node-a",
                request,
                "retry-key",
                actor,
                "fixture-trace",
                "vm-a",
                _ => throw new InvalidOperationException("A retry must not execute host work."),
                default);
        }
    }

    private static async Task<OperationResponse> AcceptedResponseAsync(AdminActor actor, AdminServiceResult<OperationResponse> result)
    {
        await using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IAdminSessionAuthenticator>(new StaticAuthenticator(actor))
            .AddAuthentication(AdminAuthenticationDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, AdminBearerAuthenticationHandler>(AdminAuthenticationDefaults.Scheme, _ => { })
            .Services.BuildServiceProvider();
        DefaultHttpContext context = new() { RequestServices = services };
        context.Request.Path = "/api/v1/admin/clusters/node-a/vms/vm-a/power";
        context.Request.Headers.Authorization = "Bearer fixture-token";
        Check((await context.AuthenticateAsync(AdminAuthenticationDefaults.Scheme)).Succeeded && ReferenceEquals(AdminIdentity.Get(context), actor), "The response must use the authenticated request actor.");
        AcceptanceController controller = new() { ControllerContext = new ControllerContext { HttpContext = context } };
        if (controller.Accept(result) is not JsonResult { StatusCode: StatusCodes.Status202Accepted, Value: Response<OperationResponse> { Data: OperationResponse data } })
        {
            throw new InvalidOperationException("A duplicate request must remain HTTP 202.");
        }

        Check(context.Response.Headers.Location == $"/api/v1/admin/clusters/{result.Operation!.Node}/operations/{result.Operation.Id}", "A retry must preserve the operation Location.");
        Check(data.Id == result.Operation.Id && data.Status == result.Operation.Status && data.CompletedAt == result.Operation.CompletedAt, "A retry must preserve operation identity and terminal state.");
        Check(data.ProvisioningIntentId == result.ProvisioningIntentId && context.Response.Headers["X-KvmControl-Provisioning-Intent"].ToString() == (result.ProvisioningIntentId ?? string.Empty), "A retry must preserve provisioning intent data and headers.");
        return data;
    }

    private sealed class AcceptanceController : AdminControllerBase
    {
        public IActionResult Accept(AdminServiceResult<OperationResponse> result)
        {
            return FromResult(result);
        }
    }

    private sealed class StaticAuthenticator(AdminActor actor) : IAdminSessionAuthenticator
    {
        public Task<AdminSessionAuthentication?> AuthenticateSessionAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AdminSessionAuthentication?>(token == "fixture-token" ? new(actor, DateTimeOffset.UtcNow.AddHours(1), "fixture-hash") : null);
        }
    }

    private static T Data<T>(IActionResult result)
        where T : class
    {
        return result is JsonResult { StatusCode: 200, Value: Response<T> { Data: T data } } ? data : throw new InvalidOperationException("Unexpected operation response.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

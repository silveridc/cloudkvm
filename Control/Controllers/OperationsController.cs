using Control.Model;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters/{node}/operations")]
[AdminPermission("operation.read")]
public sealed class OperationsController(OperationQueryService operationQueryService) : AdminControllerBase
{
    // Newest first; before is an exclusive creation-time cursor.
    [HttpGet]
    [ProducesResponseType<Response<IReadOnlyList<OperationSummaryResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        string node,
        [FromQuery] int limit = 50,
        [FromQuery] DateTimeOffset? before = null,
        CancellationToken cancellationToken = default)
    {
        return FromResult(await operationQueryService.ListAsync(node, limit, before, CurrentActor(), cancellationToken));
    }

    [HttpGet("page")]
    [ProducesResponseType<Response<OperationPageResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Page(string node, [FromQuery] OperationPageQuery query, CancellationToken cancellationToken = default)
    {
        return FromResult(await operationQueryService.PageAsync(node, query, CurrentActor(), cancellationToken));
    }

    [HttpGet("pending")]
    [ProducesResponseType<Response<OperationPendingResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Pending(
        string node,
        [FromQuery] string kind = "creation",
        [FromQuery] string? after = null,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        return FromResult(await operationQueryService.PendingAsync(node, kind, after, limit, CurrentActor(), cancellationToken));
    }

    // Long-poll for a terminal state; queued or running work becomes Aborted if its owner's heartbeat is lost.
    [HttpGet("{id}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string node, string id, [FromQuery] int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        return FromResult(await operationQueryService.GetAsync(node, id, waitSeconds, CurrentActor(), cancellationToken));
    }
}

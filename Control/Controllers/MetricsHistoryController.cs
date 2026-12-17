using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class MetricsHistoryController(MetricsHistoryService metricsService) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/metrics/history")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<MetricsHistoryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHistory(string node, string name, [FromQuery] string? uuid, [FromQuery] int hours, CancellationToken cancellationToken)
    {
        return FromResult(await metricsService.GetHistoryAsync(
            node,
            name,
            uuid,
            Request.Query["uuid"].Count,
            hours,
            Request.Query["hours"].Count,
            cancellationToken));
    }
}

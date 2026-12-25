using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class HostDiagnosticsController(HostDiagnosticsService diagnostics) : AdminControllerBase
{
    [HttpGet("{node}/diagnostics")]
    [AdminSuperAdmin]
    [ProducesResponseType<Response<HostDiagnosticsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string node, [FromQuery] int? minutes, [FromQuery] int? lines, CancellationToken cancellationToken)
    {
        return FromResult(await diagnostics.GetAsync(node, minutes, lines, Actor(), Correlation(), cancellationToken));
    }
}

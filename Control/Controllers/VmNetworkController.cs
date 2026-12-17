using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VmNetworkController(VmNetworkService vmNetworkService) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/network")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<VmNetworkResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string node, string name, [FromQuery] string? uuid, CancellationToken cancellationToken)
    {
        return FromResult(await vmNetworkService.GetAsync(node, name, uuid, CurrentActor(), cancellationToken));
    }
}

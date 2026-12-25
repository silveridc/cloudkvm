using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VmResourceLimitsController(VmResourceLimitService limits) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/limits")]
    [ProducesResponseType<Response<VmResourceLimitsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string node, string name, [FromQuery] string? uuid, CancellationToken cancellationToken)
    {
        return FromResult(await limits.GetAsync(node, name, uuid, CurrentActor(), cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/limits")]
    [ProducesResponseType<Response<VmResourceLimitsUpdateResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(string node, string name, [FromQuery] string? uuid, [FromBody] VmResourceLimitsUpdateRequest? input, CancellationToken cancellationToken)
    {
        return FromResult(await limits.UpdateAsync(node, name, uuid, input, CurrentActor(), cancellationToken));
    }
}

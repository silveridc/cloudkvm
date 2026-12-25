using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VmOperationsController(VmOperationsService operations) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/policy")]
    public async Task<IActionResult> GetPolicy(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await operations.GetAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/policy")]
    public async Task<IActionResult> UpdatePolicy(string node, string name, VmPolicyUpdateInput? input, CancellationToken cancellationToken)
    {
        return FromResult(await operations.UpdateAsync(node, name, input, cancellationToken));
    }

    [HttpPost("{node}/vms/power/batch")]
    public async Task<IActionResult> BatchPower(string node, VmPowerBatchInput? input, CancellationToken cancellationToken)
    {
        return FromResult(await operations.BatchAsync(node, input, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }
}

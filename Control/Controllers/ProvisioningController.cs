using Control.Ipam;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters/{node}/provisioning")]
public sealed class ProvisioningController(ProvisioningService provisioningService) : AdminControllerBase
{
    [HttpGet("{id}")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<IpamCreationIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await provisioningService.GetAsync(node, id, Actor(), cancellationToken));
    }

    [HttpPost("{id}/reconcile")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<IpamCreationIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reconcile(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await provisioningService.ReconcileAsync(node, id, Actor(), cancellationToken));
    }

    [HttpPost("{id}/terminate")]
    [AdminPermission("vm.create")]
    [ProducesResponseType<Response<IpamCreationIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Terminate(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await provisioningService.TerminateAsync(node, id, Actor(), cancellationToken));
    }
}

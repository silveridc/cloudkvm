using Control.Resources;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VirtualMachineMetadataController(VirtualMachineMetadataService metadataService) : AdminControllerBase
{
    [HttpPut("{node}/vms/{name}/metadata")]
    [AdminPermission("vm.metadata.write")]
    [ManagementMetadataOnly]
    [ProducesResponseType<Response<VirtualMachineMetadata>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Save(string node, string name, VirtualMachineMetadataInput? input, CancellationToken cancellationToken)
    {
        return FromResult(await metadataService.SaveAsync(node, name, input, CurrentActor(), Correlation(), cancellationToken));
    }
}

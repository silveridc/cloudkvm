using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Control.Services;
using CreateVmHttpRequest = Control.Model.Requests.CreateVirtualMachineRequest;
using ResizeDiskHttpRequest = Control.Model.Requests.ResizeVirtualMachineDiskRequest;
using UpdateConfigHttpRequest = Control.Model.Requests.UpdateVirtualMachineConfigRequest;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class ClustersController(ClusterManagementService clusterService) : AdminControllerBase
{
    [HttpGet]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<IReadOnlyList<ClusterNodeSummaryResponse>>>(StatusCodes.Status200OK)]
    public IActionResult ListClusters()
    {
        return FromResult(clusterService.ListClusters(Actor()));
    }

    [HttpGet("{node}")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<ClusterHostStatusResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHostStatus(string node, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.GetHostStatusAsync(node, cancellationToken));
    }

    [HttpGet("{node}/inventory")]
    [AdminPermission("inventory.read")]
    [ProducesResponseType<Response<NodeInventoryResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInventory(string node, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.GetInventoryAsync(node, cancellationToken));
    }

    [HttpGet("{node}/vms")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<IReadOnlyList<VirtualMachineResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListVirtualMachines(string node, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.ListVirtualMachinesAsync(node, Actor(), cancellationToken));
    }

    [HttpGet("{node}/adoptions/candidates")]
    [AdminPermission("vm.adopt")]
    [ProducesResponseType<Response<VirtualMachineAdoptionCandidatesResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAdoptionCandidates(string node, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.ListAdoptionCandidatesAsync(node, cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/adoption")]
    [AdminPermission("vm.adopt")]
    [ProducesResponseType<Response<VirtualMachineAdoptionPreviewResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAdoptionPreview(string node, string name, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.GetAdoptionPreviewAsync(node, name, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/adoption")]
    [AdminPermission("vm.adopt")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> AdoptExistingVirtualMachine(string node, string name, AdoptExistingVirtualMachineRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.AdoptExistingVirtualMachineAsync(node, name, request, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<VirtualMachineResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVirtualMachine(string node, string name, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.GetVirtualMachineAsync(node, name, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/power")]
    [AdminPermission("vm.power")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ChangePowerState(string node, string name, ChangeVirtualMachinePowerStateRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.ChangePowerStateAsync(node, name, request, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms")]
    [AdminPermission("vm.create")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateVirtualMachine(string node, CreateVmHttpRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.CreateVirtualMachineAsync(node, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}")]
    [AdminPermission("vm.delete")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DeleteVirtualMachine(string node, string name, [FromQuery] bool force = false, [FromQuery] bool deleteStorage = true, CancellationToken cancellationToken = default, [FromQuery] string? expectedUuid = null)
    {
        return FromResult(await clusterService.DeleteVirtualMachineAsync(node, name, force, deleteStorage, expectedUuid, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/config")]
    [AdminPermission("vm.read")]
    [ProducesResponseType<Response<VirtualMachineConfigResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVirtualMachineConfig(string node, string name, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.GetVirtualMachineConfigAsync(node, name, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/config")]
    [AdminPermission("vm.configure")]
    [ProducesResponseType<Response<UpdateVirtualMachineConfigResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateVirtualMachineConfig(string node, string name, UpdateConfigHttpRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.UpdateVirtualMachineConfigAsync(node, name, request, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/disk")]
    [AdminPermission("vm.resize")]
    [ProducesResponseType<Response<VirtualMachineSystemDiskResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResizeVirtualMachineDisk(string node, string name, ResizeDiskHttpRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await clusterService.ResizeVirtualMachineDiskAsync(node, name, request, cancellationToken));
    }

    // Put the one-use ticket in a secure HttpOnly cookie; keep the VNC password in the noVNC URL fragment.
    [HttpPost("{node}/vms/{name}/consoles")]
    [AdminPermission("vm.console")]
    [ProducesResponseType<Response<VncConsoleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OpenVncConsole(string node, string name, CancellationToken cancellationToken)
    {
        AdminServiceResult<VncConsoleSessionResult> result = await clusterService.OpenVncConsoleAsync(node, name, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return result.ErrorResult!;
        }

        WriteVncCookie(result.Data.Ticket);
        return Success(result.Data.Console);
    }
}

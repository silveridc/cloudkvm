using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class StorageController(StorageManagementService storage) : AdminControllerBase
{
    [HttpGet("{node}/storage/pools")]
    [ProducesResponseType<Response<IReadOnlyList<StoragePoolResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPools(string node, CancellationToken cancellationToken)
    {
        return FromResult(await storage.ListPoolsAsync(node, cancellationToken));
    }

    [HttpGet("{node}/storage/isos")]
    [ProducesResponseType<Response<IsoLibraryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListIsos(string node, CancellationToken cancellationToken)
    {
        return FromResult(await storage.ListIsosAsync(node, cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/media")]
    [ProducesResponseType<Response<VmMediaResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMedia(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await storage.GetMediaAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/media")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> MountIso(string node, string name, MountVmIsoRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await storage.MountIsoAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/media")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> EjectIso(string node, string name, [FromQuery] string? expectedUuid, [FromQuery] bool applyLive = false, CancellationToken cancellationToken = default)
    {
        return FromResult(await storage.EjectIsoAsync(node, name, expectedUuid, applyLive, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/disks")]
    [ProducesResponseType<Response<IReadOnlyList<VmDataDiskResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListDataDisks(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await storage.ListDataDisksAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/disks")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateDataDisk(string node, string name, CreateDataDiskRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await storage.CreateDataDiskAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/disks/{target}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResizeDataDisk(string node, string name, string target, Model.Requests.ResizeDataDiskRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await storage.ResizeDataDiskAsync(node, name, target, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/disks/{target}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DetachDataDisk(string node, string name, string target, [FromQuery] string? expectedUuid, [FromQuery] bool deleteFile = false, CancellationToken cancellationToken = default)
    {
        return FromResult(await storage.DetachDataDiskAsync(node, name, target, expectedUuid, deleteFile, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }
}

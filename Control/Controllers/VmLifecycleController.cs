using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VmLifecycleController(VmLifecycleService lifecycle) : AdminControllerBase
{
    [HttpPost("{node}/vms/{name}/credentials")]
    [ProducesResponseType<Response<VmCredentialsResetResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetCredentials(string node, string name, ResetVmCredentialsRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.ResetCredentialsAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/rescue")]
    [ProducesResponseType<Response<VmRescueStateResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRescueMode(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.GetRescueModeAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/rescue")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> SetRescueMode(string node, string name, SetVmRescueModeRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.SetRescueModeAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/reinstall")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Reinstall(string node, string name, ReinstallVmRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.ReinstallAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/recycle")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Recycle(string node, string name, RecycleVmRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.RecycleVmAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/recyclebin")]
    [ProducesResponseType<Response<IReadOnlyList<VmRecycleBinItemResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRecycleBin(string node, [FromQuery] bool includeHistory = false, CancellationToken cancellationToken = default)
    {
        return FromResult(await lifecycle.ListRecycleBinAsync(node, includeHistory, cancellationToken));
    }

    [HttpGet("{node}/recyclebin/{id}")]
    [ProducesResponseType<Response<VmRecycleBinItemResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRecycleBinItem(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.GetRecycleBinItemAsync(node, id, cancellationToken));
    }

    [HttpPost("{node}/recyclebin/{id}/restore")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Restore(string node, string id, RestoreRecycledVmRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.RestoreVmAsync(node, id, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/recyclebin/{id}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Purge(string node, string id, [FromQuery] bool deleteStorage = true, CancellationToken cancellationToken = default)
    {
        return FromResult(await lifecycle.PurgeVmAsync(node, id, deleteStorage, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/template")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ConvertToTemplate(string node, string name, ConvertVmToTemplateRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.ConvertToTemplateAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/clone")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Clone(string node, string name, CloneVmRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.CloneAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/hardware")]
    [ProducesResponseType<Response<VmHardwareOptionsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHardwareOptions(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.GetHardwareOptionsAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/hardware")]
    [ProducesResponseType<Response<VmHardwareOptionsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateHardwareOptions(string node, string name, UpdateVmHardwareOptionsRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.UpdateHardwareOptionsAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/cloudinit")]
    [ProducesResponseType<Response<VmCloudInitResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateCloudInit(string node, string name, UpdateVmCloudInitRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await lifecycle.UpdateCloudInitAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }
}

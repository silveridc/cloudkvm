using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class PassthroughController(AdvancedFeatureService service) : AdminControllerBase
{
    [HttpGet("{node}/hardware/pci")]
    [ProducesResponseType<Response<IReadOnlyList<HostPciDeviceResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPciDevices(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListPciDevicesAsync(node, cancellationToken));
    }

    [HttpGet("{node}/hardware/usb")]
    [ProducesResponseType<Response<IReadOnlyList<HostUsbDeviceResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListUsbDevices(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListUsbDevicesAsync(node, cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/passthrough")]
    [ProducesResponseType<Response<VmPassthroughResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVmPassthrough(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.GetVmPassthroughAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/passthrough/pci")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> AttachPci(string node, string name, AttachPciDeviceRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.AttachPciAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/passthrough/pci/{address}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DetachPci(string node, string name, string address, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.DetachPciAsync(node, name, address, expectedUuid, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/passthrough/usb")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> AttachUsb(string node, string name, AttachUsbDeviceRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.AttachUsbAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/passthrough/usb/{vendorProduct}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DetachUsb(string node, string name, string vendorProduct, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.DetachUsbAsync(node, name, vendorProduct, expectedUuid, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }
}

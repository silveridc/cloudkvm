using Control.Ipam;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/ipam")]
public sealed class IpamController(IpamManagementService ipamService) : AdminControllerBase
{
    [HttpGet("pools")]
    [ProducesResponseType<Response<IpamPage<IpamPool>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Pools([FromQuery] string? node, [FromQuery] string? after, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        return FromResult(await ipamService.ListPoolsAsync(Actor(), node, after, limit, cancellationToken));
    }

    [HttpGet("pools/{id}")]
    [ProducesResponseType<Response<IpamPool>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Pool(string id, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.GetPoolAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("pools")]
    [ProducesResponseType<Response<IpamPool>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreatePool(IpamPoolInput input, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.CreatePoolAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("pools/{id}")]
    [ProducesResponseType<Response<IpamPool>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePool(string id, IpamPoolInput input, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.UpdatePoolAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("pools/{id}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeletePool(string id, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.DeletePoolAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("pools/{id}/addresses")]
    [ProducesResponseType<Response<IpamPage<IpamAddress>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Addresses(string id, [FromQuery] string? after, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        return FromResult(await ipamService.ListAddressesAsync(id, Actor(), after, limit, cancellationToken));
    }

    [HttpPost("pools/{id}/addresses")]
    [ProducesResponseType<Response<IReadOnlyList<IpamAddress>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RegisterAddresses(string id, IpamAddressRegistration input, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.RegisterAddressesAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("pools/{id}/addresses/{addressId}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteAddress(string id, string addressId, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.DeleteAddressAsync(id, addressId, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("pools/{id}/bindings")]
    [ProducesResponseType<Response<IpamPage<IpamBinding>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Bindings(string id, [FromQuery] string? after, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        return FromResult(await ipamService.ListBindingsAsync(id, Actor(), after, limit, cancellationToken));
    }

    [HttpGet("bindings/{id}")]
    [ProducesResponseType<Response<IpamBinding>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Binding(string id, CancellationToken cancellationToken)
    {
        return FromResult(await ipamService.GetBindingAsync(id, Actor(), cancellationToken));
    }
}

using Control.Security;
using Control.Services;
using HttpCreateBridgeRequest = Control.Model.Requests.CreateBridgeRequest;
using HttpCreateNatRuleRequest = Control.Model.Requests.CreateNatRuleRequest;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters/{node}/networks")]
public sealed class NetworksController(NetworkManagementService networkService) : AdminControllerBase
{
    [HttpGet("bridges")]
    [AdminPermission("network.read")]
    [ProducesResponseType<Response<IReadOnlyList<BridgeResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBridges(string node, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.ListBridgesAsync(node, cancellationToken));
    }

    [HttpPost("bridges")]
    [AdminPermission("network.bridge.create")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateBridge(string node, HttpCreateBridgeRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.CreateBridgeAsync(node, request, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }

    [HttpDelete("bridges/{name}")]
    [AdminPermission("network.bridge.delete")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DeleteBridge(string node, string name, [FromQuery] string type, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.DeleteBridgeAsync(node, name, type, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }

    [HttpGet("natrules")]
    [AdminPermission("network.read")]
    [ProducesResponseType<Response<IReadOnlyList<NatRuleResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListNatRules(string node, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.ListNatRulesAsync(node, cancellationToken));
    }

    [HttpPost("natrules")]
    [AdminPermission("network.nat.create")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateNatRule(string node, HttpCreateNatRuleRequest request, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.CreateNatRuleAsync(node, request, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }

    [HttpDelete("natrules/{id}")]
    [AdminPermission("network.nat.delete")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DeleteNatRule(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await networkService.DeleteNatRuleAsync(node, id, IdempotencyKey(), CurrentActor(), Correlation(), cancellationToken));
    }
}

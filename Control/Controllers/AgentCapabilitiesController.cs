using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin")]
public sealed class AgentCapabilitiesController(AgentCapabilityService capabilityService) : AdminControllerBase
{
    [HttpGet("clusters/{node}/capabilities")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<AgentCapabilitiesResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCapabilities(string node, CancellationToken cancellationToken)
    {
        return FromResult(await capabilityService.GetCapabilitiesAsync(node, cancellationToken));
    }

    [HttpPut("resources/nodes/{id}/agentbinding")]
    [AdminSuperAdmin]
    [ProducesResponseType<Response<NodeResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> BindAgent(string id, AgentBindingInput input, CancellationToken cancellationToken)
    {
        return FromResult(await capabilityService.BindAgentAsync(id, input, Actor(), Correlation(), cancellationToken));
    }
}

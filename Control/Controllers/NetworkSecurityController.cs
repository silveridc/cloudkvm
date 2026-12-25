using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class NetworkSecurityController(AdvancedFeatureService service) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/firewall")]
    [ProducesResponseType<Response<IReadOnlyList<VmFirewallRuleResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListFirewallRules(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListFirewallRulesAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/firewall")]
    [ProducesResponseType<Response<VmFirewallRuleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AddFirewallRule(string node, string name, CreateVmFirewallRuleRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.AddFirewallRuleAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/firewall/{ruleId}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteFirewallRule(string node, string name, string ruleId, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteFirewallRuleAsync(node, name, ruleId, expectedUuid, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/floatingips")]
    [ProducesResponseType<Response<IReadOnlyList<FloatingIpResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListFloatingIps(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListFloatingIpsAsync(node, cancellationToken));
    }

    [HttpPost("{node}/floatingips")]
    [ProducesResponseType<Response<FloatingIpResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateFloatingIp(string node, CreateFloatingIpRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.CreateFloatingIpAsync(node, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/floatingips/{id}/bind")]
    [ProducesResponseType<Response<FloatingIpResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> BindFloatingIp(string node, string id, BindFloatingIpRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.BindFloatingIpAsync(node, id, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/floatingips/{id}/unbind")]
    [ProducesResponseType<Response<FloatingIpResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UnbindFloatingIp(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.UnbindFloatingIpAsync(node, id, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/floatingips/{id}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteFloatingIp(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteFloatingIpAsync(node, id, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/bandwidthtemplates")]
    [ProducesResponseType<Response<IReadOnlyList<BandwidthTemplateResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBandwidthTemplates(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListBandwidthTemplatesAsync(node, cancellationToken));
    }

    [HttpPost("{node}/bandwidthtemplates")]
    [ProducesResponseType<Response<BandwidthTemplateResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateBandwidthTemplate(string node, CreateBandwidthTemplateRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.CreateBandwidthTemplateAsync(node, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/bandwidthtemplates/{id}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteBandwidthTemplate(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteBandwidthTemplateAsync(node, id, Actor(), Correlation(), cancellationToken));
    }
}

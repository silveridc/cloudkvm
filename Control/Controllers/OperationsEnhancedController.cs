using Control.Model.Requests;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin")]
public sealed class OperationsEnhancedController(OperationsEnhancedService service) : AdminControllerBase
{
    [HttpGet("alerts/rules")]
    [ProducesResponseType<Response<IReadOnlyList<AlertRuleResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAlertRules(CancellationToken cancellationToken)
    {
        return FromResult(await service.ListAlertRulesAsync(cancellationToken));
    }

    [HttpPost("alerts/rules")]
    [ProducesResponseType<Response<AlertRuleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateAlertRule(CreateAlertRuleRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.CreateAlertRuleAsync(request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("alerts/rules/{id}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteAlertRule(string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteAlertRuleAsync(id, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("alerts/events")]
    [ProducesResponseType<Response<IReadOnlyList<AlertEventResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAlertEvents(CancellationToken cancellationToken)
    {
        return FromResult(await service.ListAlertEventsAsync(cancellationToken));
    }

    [HttpGet("tokens")]
    [AdminSelfService]
    [ProducesResponseType<Response<IReadOnlyList<ApiTokenResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTokens(CancellationToken cancellationToken)
    {
        return FromResult(await service.ListMyTokensAsync(Actor(), cancellationToken));
    }

    [HttpPost("tokens")]
    [AdminSelfService]
    [ProducesResponseType<Response<IssuedApiTokenResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateToken(CreateApiTokenRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.CreateMyTokenAsync(request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("tokens/{id}")]
    [AdminSelfService]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RevokeToken(string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.RevokeMyTokenAsync(id, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("auth/totp")]
    [AdminSelfService]
    [ProducesResponseType<Response<TotpStatusResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTotpStatus(CancellationToken cancellationToken)
    {
        return FromResult(await service.GetTotpStatusAsync(Actor(), cancellationToken));
    }

    [HttpPost("auth/totp/setup")]
    [AdminSelfService]
    [ProducesResponseType<Response<TotpSetupResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetupTotp(CancellationToken cancellationToken)
    {
        return FromResult(await service.SetupTotpAsync(Actor(), cancellationToken));
    }

    [HttpPost("auth/totp/enable")]
    [AdminSelfService]
    [ProducesResponseType<Response<TotpEnableResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> EnableTotp(VerifyTotpCodeRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.EnableTotpAsync(request, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("auth/totp/disable")]
    [AdminSelfService]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DisableTotp(VerifyTotpCodeRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.DisableTotpAsync(request, Actor(), Correlation(), cancellationToken));
    }
}

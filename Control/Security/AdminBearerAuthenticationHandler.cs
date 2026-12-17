using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Primitives;
using System.Security.Claims;
using System.Text.Encodings.Web;
using ApiResponse = Control.Model.Response.Response;

namespace Control.Security;

public sealed class AdminBearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAdminSessionAuthenticator authenticator) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AdminApiPath.IsAdminApiPath(Request.Path))
        {
            return AuthenticateResult.NoResult();
        }

        if (!Request.Headers.TryGetValue("Authorization", out StringValues authorization))
        {
            return AuthenticateResult.NoResult();
        }

        if (authorization.Count != 1)
        {
            return AuthenticateResult.Fail("Invalid authorization header.");
        }

        string value = authorization.ToString();
        if (value.Length > 1031 || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        string token = value[7..];
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024)
        {
            return AuthenticateResult.Fail("Invalid bearer token.");
        }

        AdminSessionAuthentication? session = await authenticator.AuthenticateSessionAsync(token, Context.RequestAborted);
        if (session is null)
        {
            return AuthenticateResult.Fail("Authentication failed.");
        }

        ClaimsPrincipal principal = AdminIdentity.CreatePrincipal(session.Actor);
        AdminIdentity.Set(Context, session.Actor, session.ExpiresAt, session.SessionHash, principal);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        await ApiResponse.WriteAsync(
            Context,
            Resources.Localization.API.admin_authentication_failed,
            ResponseCode.Unauthorized,
            StatusCodes.Status401Unauthorized,
            headers => headers.WWWAuthenticate = AdminAuthenticationDefaults.Scheme);
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        await ApiResponse.WriteAsync(Context, "Permission denied.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
    }
}

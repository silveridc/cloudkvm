using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Control.Security;

public sealed record IssuedJwtToken(string Token, string SessionId, DateTimeOffset ExpiresAt);

public sealed record ValidatedJwtToken(string UserId, string SessionId, DateTimeOffset ExpiresAt);

public sealed class JwtTokenService
{
    private const int _minimumKeyBytes = 32;
    private const int _maximumKeyBytes = 512;
    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };
    private readonly SymmetricSecurityKey _signingKey;
    private readonly SigningCredentials _credentials;
    private readonly TokenValidationParameters _validationParameters;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly TimeSpan _lifetime;

    public JwtTokenService(JwtOptions options, bool allowEphemeralKey)
    {
        ArgumentNullException.ThrowIfNull(options);
        string issuer = options.Issuer?.Trim() ?? string.Empty;
        string audience = options.Audience?.Trim() ?? string.Empty;
        if (issuer.Length is < 1 or > 128)
        {
            throw new InvalidOperationException("Jwt:Issuer must be between 1 and 128 characters.");
        }

        if (audience.Length is < 1 or > 128)
        {
            throw new InvalidOperationException("Jwt:Audience must be between 1 and 128 characters.");
        }

        if (options.ExpirationHours is < 1 or > 168)
        {
            throw new InvalidOperationException("Jwt:ExpirationHours must be between 1 and 168.");
        }

        byte[] keyBytes;
        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            if (!allowEphemeralKey)
            {
                throw new InvalidOperationException("Jwt:SigningKey is required outside Development and must be at least 32 bytes.");
            }

            // Ephemeral key avoids persisting unsigned defaults while keeping Development startup self-contained.
            keyBytes = RandomNumberGenerator.GetBytes(_minimumKeyBytes);
        }
        else
        {
            keyBytes = Encoding.UTF8.GetBytes(options.SigningKey);
            if (keyBytes.Length is < _minimumKeyBytes or > _maximumKeyBytes)
            {
                throw new InvalidOperationException("Jwt:SigningKey must be between 32 and 512 UTF-8 bytes.");
            }
        }

        _issuer = issuer;
        _audience = audience;
        _lifetime = TimeSpan.FromHours(options.ExpirationHours);
        _signingKey = new SymmetricSecurityKey(keyBytes);
        _credentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256);
        _validationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _signingKey,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = _issuer,
            ValidateAudience = true,
            ValidAudience = _audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    }

    public static JwtTokenService CreateEphemeral()
    {
        return new JwtTokenService(new JwtOptions(), true);
    }

    public IssuedJwtToken Issue(AdminActor actor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        string sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        DateTimeOffset expiresAt = now.Add(_lifetime);
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = _issuer,
            Audience = _audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [JwtRegisteredClaimNames.Sub] = actor.Id,
                [JwtRegisteredClaimNames.Jti] = sessionId,
                [JwtRegisteredClaimNames.Name] = actor.UserName,
                ["role"] = actor.Role,
                ["all_nodes"] = actor.AllNodes,
            },
        };
        string token = _handler.CreateToken(descriptor);
        return new IssuedJwtToken(token, sessionId, expiresAt);
    }

    public async Task<ValidatedJwtToken?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024 || !HasThreeSegments(token))
        {
            return null;
        }

        TokenValidationResult result = await _handler.ValidateTokenAsync(token, _validationParameters);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return null;
        }

        if (!jwt.TryGetClaim(JwtRegisteredClaimNames.Sub, out Claim? subClaim) || string.IsNullOrWhiteSpace(subClaim.Value))
        {
            return null;
        }

        if (!jwt.TryGetClaim(JwtRegisteredClaimNames.Jti, out Claim? jtiClaim) || string.IsNullOrWhiteSpace(jtiClaim.Value))
        {
            return null;
        }

        DateTimeOffset expiresAt = new(DateTime.SpecifyKind(jwt.ValidTo, DateTimeKind.Utc));
        return new ValidatedJwtToken(subClaim.Value, jtiClaim.Value, expiresAt);
    }

    private static bool HasThreeSegments(string token)
    {
        int first = token.IndexOf('.');
        if (first <= 0)
        {
            return false;
        }

        int second = token.IndexOf('.', first + 1);
        if (second <= first + 1 || second >= token.Length - 1)
        {
            return false;
        }

        return token.IndexOf('.', second + 1) == -1;
    }
}

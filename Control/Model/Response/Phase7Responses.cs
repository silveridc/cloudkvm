namespace Control.Model.Response;

public sealed record AlertRuleResponse(
    string Id,
    string Name,
    string Metric,
    double Threshold,
    string NodeFilter,
    bool HasWebhook,
    bool Enabled,
    DateTimeOffset CreatedAt);

public sealed record AlertEventResponse(
    string Id,
    string RuleId,
    string RuleName,
    string NodeName,
    string Metric,
    double ObservedValue,
    double Threshold,
    string State,
    DateTimeOffset TriggeredAt,
    DateTimeOffset? ResolvedAt);

public sealed record ApiTokenResponse(
    string Id,
    string Name,
    string Prefix,
    IReadOnlyList<string> Permissions,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    bool Revoked,
    DateTimeOffset CreatedAt);

public sealed record IssuedApiTokenResponse(
    ApiTokenResponse Token,
    string PlainTextToken);

public sealed record TotpStatusResponse(
    bool Enabled,
    bool Configured,
    int RecoveryCodesRemaining);

public sealed record TotpSetupResponse(
    string SecretBase32,
    string OtpAuthUri);

public sealed record TotpEnableResponse(
    bool Enabled,
    IReadOnlyList<string> RecoveryCodes);

namespace Control.Model.Requests;

public sealed record CreateAlertRuleRequest(
    string Name,
    string Metric,
    double Threshold,
    string? NodeFilter = null,
    string? WebhookUrl = null,
    bool Enabled = true);

public sealed record CreateApiTokenRequest(
    string Name,
    int ExpiresInDays = 30,
    IReadOnlyList<string>? Permissions = null);

public sealed record VerifyTotpCodeRequest(string Code);

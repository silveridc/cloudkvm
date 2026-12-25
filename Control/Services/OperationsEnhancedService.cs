using Control.Data.Entity;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Control.Services;

public sealed class OperationsEnhancedService(
    Phase7Store store,
    IDataProtectionProvider dataProtectionProvider,
    AuditWriter auditWriter)
{
    public const string ApiTokenPrefix = "kvmt_";
    private const string _totpProtectorPurpose = "KvmControl.UserTotp.v1";
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<AdminServiceResult<IReadOnlyList<AlertRuleResponse>>> ListAlertRulesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AlertRuleRow> rows = await store.ListAlertRulesAsync(cancellationToken);
        return AdminServiceResult<IReadOnlyList<AlertRuleResponse>>.Ok(rows.Select(Phase7Store.ToRuleResponse).ToArray());
    }

    public async Task<AdminServiceResult<AlertRuleResponse>> CreateAlertRuleAsync(CreateAlertRuleRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 64)
        {
            return AdminServiceResult<AlertRuleResponse>.ValidationError("name", "Alert rule name is required (max 64 chars).");
        }

        string metric = request.Metric.Trim().ToLowerInvariant();
        if (metric is not ("cpu" or "memory" or "disk" or "offline"))
        {
            return AdminServiceResult<AlertRuleResponse>.ValidationError("metric", "Metric must be cpu, memory, disk, or offline.");
        }

        if (metric != "offline" && request.Threshold is <= 0 or > 100)
        {
            return AdminServiceResult<AlertRuleResponse>.ValidationError("threshold", "Percentage threshold must be between 0 and 100.");
        }

        string webhook = (request.WebhookUrl ?? string.Empty).Trim();
        if (webhook.Length > 0 && !AlertEvaluatorService.IsSafeWebhookUrl(webhook))
        {
            return AdminServiceResult<AlertRuleResponse>.ValidationError("webhookUrl", "Webhook URL must be a valid non-loopback http(s) URL.");
        }

        AlertRuleRow created = await store.AddAlertRuleAsync(
            new AlertRuleRow
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = request.Name.Trim(),
                Metric = metric,
                Threshold = metric == "offline" ? 1.0 : request.Threshold,
                NodeFilter = (request.NodeFilter ?? string.Empty).Trim(),
                WebhookUrl = webhook,
                Enabled = request.Enabled,
                CreatedAt = DateTime.UtcNow,
            },
            cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "alerts.rule.create", created.Name, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<AlertRuleResponse>.Ok(Phase7Store.ToRuleResponse(created));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteAlertRuleAsync(string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (!await store.DeleteAlertRuleAsync(id, cancellationToken))
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "alerts.rule.delete", id, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<AlertEventResponse>>> ListAlertEventsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AlertEventRow> rows = await store.ListAlertEventsAsync(100, cancellationToken);
        return AdminServiceResult<IReadOnlyList<AlertEventResponse>>.Ok(rows.Select(Phase7Store.ToEventResponse).ToArray());
    }

    public async Task<AdminServiceResult<IReadOnlyList<ApiTokenResponse>>> ListMyTokensAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<ApiTokenResponse>>.Ok(await store.ListTokensAsync(actor.Id, cancellationToken));
    }

    public async Task<AdminServiceResult<IssuedApiTokenResponse>> CreateMyTokenAsync(CreateApiTokenRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 64)
        {
            return AdminServiceResult<IssuedApiTokenResponse>.ValidationError("name", "Token name is required (max 64 chars).");
        }

        if (request.ExpiresInDays is < 1 or > 365)
        {
            return AdminServiceResult<IssuedApiTokenResponse>.ValidationError("expiresInDays", "Expiry must be between 1 and 365 days.");
        }

        // Enforce least-privilege: token permissions can never exceed the issuing actor's own grants.
        string[] requested = request.Permissions?.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        string[] effective = requested.Length == 0
            ? actor.Permissions.ToArray()
            : requested.Where(perm => actor.Can(perm)).ToArray();
        if (effective.Length == 0)
        {
            return AdminServiceResult<IssuedApiTokenResponse>.ValidationError("permissions", "At least one authorized permission is required.");
        }

        string secret = ApiTokenPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        string prefix = secret[..12];
        string hash = TotpUtility.HashValue(secret);
        DateTime now = DateTime.UtcNow;
        ApiTokenRow row = await store.AddTokenAsync(
            new ApiTokenRow
            {
                Id = Guid.NewGuid().ToString("N"),
                OwnerUserId = actor.Id,
                OwnerUserName = actor.UserName,
                Name = request.Name.Trim(),
                TokenPrefix = prefix,
                TokenHash = hash,
                PermissionsJson = JsonSerializer.Serialize(effective, _json),
                ExpiresAt = now.AddDays(request.ExpiresInDays),
                Revoked = false,
                CreatedAt = now,
            },
            cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "token.create", row.Name, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<IssuedApiTokenResponse>.Ok(new IssuedApiTokenResponse(Phase7Store.ToTokenResponse(row), secret));
    }

    public async Task<AdminServiceResult<DeletedResponse>> RevokeMyTokenAsync(string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (!await store.RevokeTokenAsync(actor.Id, id, cancellationToken))
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "token.revoke", id, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<TotpStatusResponse>> GetTotpStatusAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        UserTotpRow? row = await store.GetTotpAsync(actor.Id, cancellationToken);
        if (row is null)
        {
            return AdminServiceResult<TotpStatusResponse>.Ok(new TotpStatusResponse(false, false, 0));
        }

        string[] recoveryHashes = JsonSerializer.Deserialize<string[]>(row.RecoveryHashesJson, _json) ?? [];
        return AdminServiceResult<TotpStatusResponse>.Ok(new TotpStatusResponse(row.Enabled, true, recoveryHashes.Length));
    }

    public async Task<AdminServiceResult<TotpSetupResponse>> SetupTotpAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        string secret = TotpUtility.GenerateSecretBase32();
        string protectedSecret = dataProtectionProvider.CreateProtector(_totpProtectorPurpose).Protect(secret);
        await store.UpsertTotpAsync(
            new UserTotpRow
            {
                UserId = actor.Id,
                ProtectedSecret = protectedSecret,
                Enabled = false,
                RecoveryHashesJson = "[]",
                UpdatedAt = DateTime.UtcNow,
            },
            cancellationToken);
        string uri = TotpUtility.BuildOtpAuthUri("KvmControl", actor.UserName, secret);
        return AdminServiceResult<TotpSetupResponse>.Ok(new TotpSetupResponse(secret, uri));
    }

    public async Task<AdminServiceResult<TotpEnableResponse>> EnableTotpAsync(VerifyTotpCodeRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        UserTotpRow? row = await store.GetTotpAsync(actor.Id, cancellationToken);
        if (row is null)
        {
            return AdminServiceResult<TotpEnableResponse>.Fail("Run TOTP setup first.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string secret = dataProtectionProvider.CreateProtector(_totpProtectorPurpose).Unprotect(row.ProtectedSecret);
        if (!TotpUtility.VerifyCode(secret, request?.Code, DateTimeOffset.UtcNow))
        {
            return AdminServiceResult<TotpEnableResponse>.ValidationError("code", "Invalid 6-digit TOTP code.");
        }

        string[] recoveryCodes = Enumerable.Range(0, 8)
            .Select(_ => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(5)))
            .ToArray();
        string[] hashes = recoveryCodes.Select(TotpUtility.HashValue).ToArray();
        row.Enabled = true;
        row.RecoveryHashesJson = JsonSerializer.Serialize(hashes, _json);
        row.UpdatedAt = DateTime.UtcNow;
        await store.UpsertTotpAsync(row, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "auth.totp.enable", actor.UserName, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<TotpEnableResponse>.Ok(new TotpEnableResponse(true, recoveryCodes));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DisableTotpAsync(VerifyTotpCodeRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        UserTotpRow? row = await store.GetTotpAsync(actor.Id, cancellationToken);
        if (row is null)
        {
            return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
        }

        if (row.Enabled)
        {
            string code = (request?.Code ?? string.Empty).Trim();
            string secret = dataProtectionProvider.CreateProtector(_totpProtectorPurpose).Unprotect(row.ProtectedSecret);
            string[] hashes = JsonSerializer.Deserialize<string[]>(row.RecoveryHashesJson, _json) ?? [];
            string codeHash = TotpUtility.HashValue(code.ToLowerInvariant());
            bool valid = TotpUtility.VerifyCode(secret, code, DateTimeOffset.UtcNow) || hashes.Contains(codeHash, StringComparer.Ordinal);
            if (!valid)
            {
                return AdminServiceResult<DeletedResponse>.ValidationError("code", "Valid TOTP code or recovery code is required to disable 2FA.");
            }
        }

        await store.DeleteTotpAsync(actor.Id, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "auth.totp.disable", actor.UserName, "succeeded", CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }
}

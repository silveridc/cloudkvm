using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Response;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Control.Services;

public sealed class Phase7Store(ControlDatabase database)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<AlertRuleRow>> ListAlertRulesAsync(CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.AlertRules.AsNoTracking().OrderBy(row => row.Name).ToListAsync(cancellationToken);
    }

    public async Task<AlertRuleRow> AddAlertRuleAsync(AlertRuleRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.AlertRules.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return row;
    }

    public async Task<bool> DeleteAlertRuleAsync(string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.AlertRules.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<AlertEventRow>> ListAlertEventsAsync(int limit, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.AlertEvents.AsNoTracking()
            .OrderByDescending(row => row.TriggeredAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<AlertEventRow?> GetOpenAlertAsync(string ruleId, string nodeName, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.AlertEvents.AsNoTracking()
            .FirstOrDefaultAsync(row => row.RuleId == ruleId && row.NodeName == nodeName && row.State == "firing", cancellationToken);
    }

    public async Task<AlertEventRow> AddAlertEventAsync(AlertEventRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.AlertEvents.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return row;
    }

    public async Task ResolveAlertEventAsync(string eventId, DateTime resolvedAtUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await context.AlertEvents
            .Where(row => row.Id == eventId && row.State == "firing")
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(row => row.State, "resolved")
                    .SetProperty(row => row.ResolvedAt, resolvedAtUtc),
                cancellationToken);
    }

    public async Task<IReadOnlyList<ApiTokenResponse>> ListTokensAsync(string ownerUserId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        List<ApiTokenRow> rows = await context.ApiTokens.AsNoTracking()
            .Where(row => row.OwnerUserId == ownerUserId)
            .OrderByDescending(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        return rows.Select(ToTokenResponse).ToArray();
    }

    public async Task<ApiTokenRow> AddTokenAsync(ApiTokenRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.ApiTokens.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return row;
    }

    public async Task<bool> RevokeTokenAsync(string ownerUserId, string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.ApiTokens
            .Where(row => row.Id == id && row.OwnerUserId == ownerUserId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Revoked, true), cancellationToken) > 0;
    }

    public async Task<ApiTokenRow?> FindActiveTokenByHashAsync(string tokenHash, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.ApiTokens.AsNoTracking()
            .SingleOrDefaultAsync(row => row.TokenHash == tokenHash && !row.Revoked && row.ExpiresAt > nowUtc, cancellationToken);
    }

    public async Task TouchTokenUsageAsync(string tokenId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await context.ApiTokens
            .Where(row => row.Id == tokenId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastUsedAt, nowUtc), cancellationToken);
    }

    public async Task<UserTotpRow?> GetTotpAsync(string userId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.UserTotps.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId, cancellationToken);
    }

    public async Task UpsertTotpAsync(UserTotpRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        UserTotpRow? existing = await context.UserTotps.SingleOrDefaultAsync(item => item.UserId == row.UserId, cancellationToken);
        if (existing is null)
        {
            context.UserTotps.Add(row);
        }
        else
        {
            existing.ProtectedSecret = row.ProtectedSecret;
            existing.Enabled = row.Enabled;
            existing.RecoveryHashesJson = row.RecoveryHashesJson;
            existing.UpdatedAt = row.UpdatedAt;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteTotpAsync(string userId, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        await context.UserTotps.Where(row => row.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }

    public static AlertRuleResponse ToRuleResponse(AlertRuleRow row)
    {
        return new AlertRuleResponse(row.Id, row.Name, row.Metric, row.Threshold, row.NodeFilter, !string.IsNullOrWhiteSpace(row.WebhookUrl), row.Enabled, new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)));
    }

    public static AlertEventResponse ToEventResponse(AlertEventRow row)
    {
        return new AlertEventResponse(row.Id, row.RuleId, row.RuleName, row.NodeName, row.Metric, row.ObservedValue, row.Threshold, row.State, new DateTimeOffset(DateTime.SpecifyKind(row.TriggeredAt, DateTimeKind.Utc)), row.ResolvedAt is { } r ? new DateTimeOffset(DateTime.SpecifyKind(r, DateTimeKind.Utc)) : null);
    }

    public static ApiTokenResponse ToTokenResponse(ApiTokenRow row)
    {
        string[] perms = JsonSerializer.Deserialize<string[]>(row.PermissionsJson, _json) ?? [];
        return new ApiTokenResponse(row.Id, row.Name, row.TokenPrefix, perms, new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)), row.LastUsedAt is { } u ? new DateTimeOffset(DateTime.SpecifyKind(u, DateTimeKind.Utc)) : null, row.Revoked, new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)));
    }
}

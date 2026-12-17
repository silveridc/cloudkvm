using Control.Data.Context;
using Control.Data.Entity;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Control.Security;

public sealed record AuditEntry(
    string ActorId,
    string ActorName,
    string Action,
    string Target,
    string Outcome,
    string? Node = null,
    string? OperationId = null,
    string? CorrelationId = null,
    string? Changes = null);

public sealed record AuditEventResponse(
    long Id,
    DateTimeOffset Time,
    string ActorId,
    string ActorName,
    string Action,
    string Target,
    string Outcome,
    string? Node,
    string? OperationId,
    string? CorrelationId,
    JsonElement? Changes);

public sealed class AuditWriter(ControlDatabase database)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
    }

    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await WriteAsync(context, entry, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // A receipt and its event commit together; Redis state and host execution remain separate transactions.
    public async Task WriteOnceAsync(string eventKey, AuditEntry entry, CancellationToken cancellationToken = default)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventKey)));
        await using ControlDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        context.AuditReceipts.Add(new AuditReceiptRow { EventKey = hash, CreatedAt = DateTime.UtcNow });
        try
        {
            await WriteAsync(context, entry, cancellationToken);
        }
        catch (DbUpdateException exception) when (ControlDatabase.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public static async Task WriteAsync(ControlDbContext context, AuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.Changes is not null)
        {
            using JsonDocument document = JsonDocument.Parse(entry.Changes);
            if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            {
                throw new ArgumentException("Audit changes must be a JSON object or array.", nameof(entry));
            }
        }

        context.AuditEvents.Add(new AuditEventRow
        {
            EventTime = DateTime.UtcNow,
            ActorId = Limit(entry.ActorId, 128),
            ActorName = Limit(entry.ActorName, 256),
            Action = Limit(entry.Action, 128),
            Target = Limit(entry.Target, 256),
            Outcome = Limit(entry.Outcome, 32),
            Node = entry.Node is null ? null : Limit(entry.Node, 63),
            OperationId = entry.OperationId is null ? null : Limit(entry.OperationId, 128),
            CorrelationId = entry.CorrelationId is null ? null : Limit(entry.CorrelationId, 128),
            ChangesJson = entry.Changes,
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AuditEventResponse>> ListAsync(int limit = 50, long? before = null, CancellationToken cancellationToken = default)
    {
        int boundedLimit = Math.Clamp(limit, 1, 100);
        await using ControlDbContext context = database.CreateContext();
        IQueryable<AuditEventRow> query = context.AuditEvents.AsNoTracking();
        if (before is not null)
        {
            query = query.Where(row => row.Id < before.Value);
        }

        List<AuditEventRow> rows = await query.OrderByDescending(row => row.Id).Take(boundedLimit).ToListAsync(cancellationToken);
        return rows.Select(row => new AuditEventResponse(
            row.Id,
            Utc(row.EventTime),
            row.ActorId,
            row.ActorName,
            row.Action,
            row.Target,
            row.Outcome,
            row.Node,
            row.OperationId,
            row.CorrelationId,
            row.ChangesJson is null ? null : JsonSerializer.Deserialize<JsonElement>(row.ChangesJson))).ToArray();
    }

    private static string Limit(string value, int length)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > length)
        {
            throw new ArgumentException("Audit value is invalid.", nameof(value));
        }

        return value;
    }

    private static DateTimeOffset Utc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}

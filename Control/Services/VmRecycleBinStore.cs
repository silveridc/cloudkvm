using Control.Data.Context;
using Control.Data.Entity;
using Control.Model.Response;
using Control.Resources;
using Microsoft.EntityFrameworkCore;

namespace Control.Services;

public sealed class VmRecycleBinStore(ControlDatabase database)
{
    public async Task<IReadOnlyList<VmRecycleBinItemResponse>> ListAsync(string nodeId, bool includeHistory, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        IQueryable<VmRecycleBinRow> query = context.VmRecycleBin.AsNoTracking().Where(row => row.NodeId == nodeId);
        if (!includeHistory)
        {
            query = query.Where(row => row.State == "recycled" || row.State == "restoring" || row.State == "purging");
        }

        List<VmRecycleBinRow> rows = await query.OrderByDescending(row => row.RecycledAt).Take(200).ToListAsync(cancellationToken);
        return rows.Select(ToResponse).ToArray();
    }

    public async Task<VmRecycleBinRow?> GetRowAsync(string id, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmRecycleBin.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<VmRecycleBinRow>> ListExpiredAsync(DateTime nowUtc, int limit, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        return await context.VmRecycleBin.AsNoTracking()
            .Where(row => row.State == "recycled" && row.ExpiresAt <= nowUtc)
            .OrderBy(row => row.ExpiresAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);
    }

    public async Task<VmRecycleBinItemResponse> AddAsync(VmRecycleBinRow row, CancellationToken cancellationToken)
    {
        await using ControlDbContext context = database.CreateContext();
        context.VmRecycleBin.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToResponse(row);
    }

    public async Task<bool> TryTransitionAsync(
        string id,
        string expectedState,
        string nextState,
        DateTime nowUtc,
        DateTime? restoredAt = null,
        DateTime? purgedAt = null,
        CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = database.CreateContext();
        int updated = await context.VmRecycleBin
            .Where(row => row.Id == id && row.State == expectedState)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(row => row.State, nextState)
                    .SetProperty(row => row.RestoredAt, row => restoredAt ?? row.RestoredAt)
                    .SetProperty(row => row.PurgedAt, row => purgedAt ?? row.PurgedAt)
                    .SetProperty(row => row.Revision, row => row.Revision + 1)
                    .SetProperty(row => row.UpdatedAt, nowUtc),
                cancellationToken);
        return updated == 1;
    }

    public static VmRecycleBinItemResponse ToResponse(VmRecycleBinRow row)
    {
        return new VmRecycleBinItemResponse(
            row.Id,
            row.NodeId,
            row.NodeName,
            row.VmName,
            row.VmUuid,
            row.PrimaryIp,
            row.OwnershipKind,
            row.State,
            row.RetentionDays,
            new DateTimeOffset(DateTime.SpecifyKind(row.RecycledAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)),
            row.RestoredAt is { } restored ? new DateTimeOffset(DateTime.SpecifyKind(restored, DateTimeKind.Utc)) : null,
            row.PurgedAt is { } purged ? new DateTimeOffset(DateTime.SpecifyKind(purged, DateTimeKind.Utc)) : null,
            row.ActorName,
            row.Revision);
    }
}

using Cluster.Data.Context;
using Cluster.Data.Entity;
using Google.Protobuf;
using Kvm.Protos;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Cluster.Persistence;

public sealed class ClusterDatabase(ClusterDatabaseClient database)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
        await using ClusterDbContext context = database.CreateContext();
        await context.Executions.Where(row => row.Status == "InProgress").ExecuteUpdateAsync(
            update => update.SetProperty(row => row.Status, "Unknown").SetProperty(row => row.CompletedAt, DateTime.UtcNow), cancellationToken);
    }

    public async Task SaveInventoryAsync(NodeInventoryReply inventory, CancellationToken cancellationToken = default)
    {
        DateTime observedAt = ParseUtc(inventory.ObservedAt);
        string snapshot = JsonFormatter.Default.Format(inventory);
        await using ClusterDbContext context = database.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // Inserting the singleton races only on its first observation; retry after a competing insert commits.
        InventoryRow? row = await context.Inventories.SingleOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (row is null)
        {
            context.Inventories.Add(new InventoryRow { Id = 1, ObservedAt = observedAt, SnapshotJson = snapshot });
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (ClusterDatabaseClient.IsUniqueViolation(exception))
            {
                context.ChangeTracker.Clear();
            }
        }

        // Updating the singleton acquires its row lock before replacing the complete image observation.
        await context.Inventories.Where(item => item.Id == 1).ExecuteUpdateAsync(
            update => update
            .SetProperty(item => item.ObservedAt, observedAt).SetProperty(item => item.SnapshotJson, snapshot),
            cancellationToken);
        await context.InventoryImages.ExecuteDeleteAsync(cancellationToken);
        context.InventoryImages.AddRange(inventory.Images.Select(image => new InventoryImageRow
        {
            File = image.File,
            Size = image.FileSizeBytes,
            Modified = ParseUtc(image.LastModifiedAt),
            VirtualSize = image.HasVirtualSizeBytes ? image.VirtualSizeBytes : null,
            Header = image.Qcow2HeaderValid,
            LastSeen = observedAt,
        }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<long> StartExecutionAsync(string method, string resource, string correlationId, CancellationToken cancellationToken = default)
    {
        await using ClusterDbContext context = database.CreateContext();
        ExecutionRow execution = new() { Method = method, Resource = resource, Correlation = correlationId, StartedAt = DateTime.UtcNow, Status = "InProgress" };
        context.Executions.Add(execution);
        await context.SaveChangesAsync(cancellationToken);
        return execution.Id;
    }

    public async Task CompleteExecutionAsync(long id, string status, CancellationToken cancellationToken = default)
    {
        await using ClusterDbContext context = database.CreateContext();
        await context.Executions.Where(row => row.Id == id && row.Status == "InProgress")
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status).SetProperty(row => row.CompletedAt, DateTime.UtcNow), cancellationToken);
    }

    private static DateTime ParseUtc(string value)
    {
        return DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None).UtcDateTime;
    }
}

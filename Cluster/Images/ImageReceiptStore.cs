using Cluster.Data.Context;
using Cluster.Data.Entity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using IDbContextTransaction = Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction;

namespace Cluster.Images;

public sealed class ImageReceiptStore(ClusterDatabaseClient database)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
        await using ClusterDbContext context = database.CreateContext();
        await context.ImageReceipts.Where(row => row.State != "Ready" && row.State != "Unknown" && row.State != "Failed")
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, "Unknown").SetProperty(row => row.Revision, row => row.Revision + 1)
                .SetProperty(row => row.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
    }

    public async Task<ImageTransferReceipt?> GetAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        await using ClusterDbContext context = database.CreateContext();
        return await ReadAsync(context, uploadId, cancellationToken);
    }

    internal async Task<ImageTransferReceipt?> FindVersionAsync(string versionId, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        ImageReceiptRow? row = await context.ImageReceipts.AsNoTracking().Where(row => row.VersionId == versionId && row.State == "Ready")
            .OrderByDescending(row => row.UpdatedAt).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Read(row);
    }

    internal async Task<(ImageTransferReceipt Receipt, bool Created)> ReserveAsync(ImageTransferReceipt receipt, ImageTransferOptions options, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(context, cancellationToken);
        ImageTransferReceipt? existing = await ReadAsync(context, receipt.UploadId, cancellationToken);
        if (existing is not null)
        {
            if (existing.Fingerprint != receipt.Fingerprint)
            {
                throw new InvalidOperationException("The upload ID is already bound to different immutable metadata.");
            }

            await transaction.CommitAsync(cancellationToken);
            return (existing, false);
        }

        if (await context.ImageReceipts.AnyAsync(row => row.VersionId == receipt.VersionId && row.State != "Failed", cancellationToken))
        {
            throw new InvalidOperationException("This image version already has an unresolved or published upload on the node.");
        }

        long reserved = await context.ImageReceipts.SumAsync(row => row.ReservedBytes, cancellationToken);
        long active = await context.ImageReceipts.LongCountAsync(row => row.State != "Ready" && row.State != "Failed", cancellationToken);
        if (reserved > options.MaximumStagingBytes - receipt.ReservedBytes || active >= options.MaximumConcurrentTransfers)
        {
            throw new InvalidOperationException("The node image transfer capacity is exhausted.");
        }

        await InsertAsync(context, receipt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (receipt, true);
    }

    internal async Task<ImageTransferReceipt> FenceAbsentAsync(ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        if (receipt.State != ImageTransferState.Failed || receipt.ReservedBytes != 0 || receipt.PublicationIntent
            || receipt.BytesWritten != 0 || receipt.FileIdentity.Length != 0)
        {
            throw new InvalidOperationException("An absent attempt can only be fenced with an unpublished empty terminal receipt.");
        }

        await using ClusterDbContext context = database.CreateContext();
        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(context, cancellationToken);
        ImageTransferReceipt? existing = await ReadAsync(context, receipt.UploadId, cancellationToken);
        if (existing is not null)
        {
            if (existing.Fingerprint != receipt.Fingerprint)
            {
                throw new InvalidOperationException("The upload ID is already bound to different immutable metadata.");
            }

            await transaction.CommitAsync(cancellationToken);
            return existing;
        }

        await InsertAsync(context, receipt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return receipt;
    }

    internal async Task<ImageTransferReceipt> SaveAsync(ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        ImageTransferReceipt next = receipt with { Revision = checked(receipt.Revision + 1), UpdatedAt = DateTimeOffset.UtcNow };
        await using ClusterDbContext context = database.CreateContext();
        string state = next.State.ToString();
        string json = JsonSerializer.Serialize(next);
        int changed = await context.ImageReceipts.Where(row => row.UploadId == next.UploadId && row.Revision == receipt.Revision)
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, state).SetProperty(row => row.ReservedBytes, next.ReservedBytes)
                .SetProperty(row => row.Revision, next.Revision).SetProperty(row => row.UpdatedAt, next.UpdatedAt.UtcDateTime)
                .SetProperty(row => row.ReceiptJson, json),
                cancellationToken);
        if (changed != 1)
        {
            throw new InvalidOperationException("The durable image receipt changed concurrently; its outcome must be queried.");
        }

        return next;
    }

    internal async Task ExpireAsync(ImageTransferOptions options, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        DateTime now = DateTime.UtcNow;
        DateTime idle = now.AddSeconds(-options.IdleTimeoutSeconds);
        DateTime validation = now.AddSeconds(-options.ValidationTimeoutSeconds);
        await context.ImageReceipts.Where(row => ((row.State == "Receiving" || row.State == "Validated") && row.UpdatedAt < idle)
                || ((row.State == "Validating" || row.State == "Publishing") && row.UpdatedAt < validation))
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, "Unknown").SetProperty(row => row.Revision, row => row.Revision + 1)
                .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
    }

    private static async Task InsertAsync(ClusterDbContext context, ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        context.ImageReceipts.Add(new ImageReceiptRow
        {
            UploadId = receipt.UploadId,
            AttemptId = receipt.AttemptId,
            VersionId = receipt.VersionId,
            State = receipt.State.ToString(),
            ReservedBytes = receipt.ReservedBytes,
            Revision = 0,
            UpdatedAt = receipt.UpdatedAt.UtcDateTime,
            ReceiptJson = JsonSerializer.Serialize(receipt),
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task LockAsync(ClusterDbContext context, CancellationToken cancellationToken)
    {
        // Both callers hold a transaction. The no-op update locks the row and reports matches with UseAffectedRows=false.
        int matched = await context.ImageTransferLocks.Where(row => row.Id == 1)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Id, row => row.Id), cancellationToken);
        if (matched != 1)
        {
            throw new InvalidOperationException("The image transfer lock is missing.");
        }
    }

    private static async Task<ImageTransferReceipt?> ReadAsync(ClusterDbContext context, string uploadId, CancellationToken cancellationToken)
    {
        ImageReceiptRow? row = await context.ImageReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.UploadId == uploadId, cancellationToken);
        return row is null ? null : Read(row);
    }

    private static ImageTransferReceipt Read(ImageReceiptRow row)
    {
        ImageTransferReceipt receipt = JsonSerializer.Deserialize<ImageTransferReceipt>(row.ReceiptJson) ?? throw new InvalidOperationException("The durable image receipt is invalid.");
        DateTimeOffset updatedAt = new(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc));
        return receipt with { State = Enum.Parse<ImageTransferState>(row.State), ReservedBytes = row.ReservedBytes, Revision = row.Revision, UpdatedAt = updatedAt };
    }
}

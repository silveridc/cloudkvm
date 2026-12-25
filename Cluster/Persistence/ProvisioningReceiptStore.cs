using Cluster.Data.Context;
using Cluster.Data.Entity;
using Cluster.Services;
using Microsoft.EntityFrameworkCore;

namespace Cluster.Persistence;

public sealed class ProvisioningReceiptStore(ClusterDatabaseClient database)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
        await using ClusterDbContext context = database.CreateContext();
        await context.ProvisioningReceipts.Where(row => row.State == "Executing" || row.State == "Deleting")
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, "Unknown").SetProperty(row => row.CanRelease, false)
                .SetProperty(row => row.Error, "AgentRestarted").SetProperty(row => row.Revision, row => row.Revision + 1)
                .SetProperty(row => row.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
    }

    public async Task<ProvisioningReceipt?> GetAsync(string creationId, CancellationToken cancellationToken)
    {
        ProvisioningIdentity.RequireId(creationId, nameof(creationId));
        await using ClusterDbContext context = database.CreateContext();
        ProvisioningReceiptRow? row = await context.ProvisioningReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.CreationId == creationId, cancellationToken);
        return row is null ? null : Read(row);
    }

    public async Task<bool> HasTrackedNameAsync(string name, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        return await context.ProvisioningReceipts.AnyAsync(row => row.Name == name, cancellationToken);
    }

    public async Task<(ProvisioningReceipt Receipt, bool Inserted)> ReserveAsync(string name, ProvisioningIdentity identity, ProvisioningReceiptState state, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        DateTime now = DateTime.UtcNow;
        context.ProvisioningReceipts.Add(new ProvisioningReceiptRow
        {
            CreationId = identity.CreationId,
            Uuid = identity.PlannedUuid,
            Name = name,
            Fingerprint = identity.RequestFingerprint,
            AgentId = identity.ExpectedAgentId,
            ImageVersionId = identity.ImageVersionId,
            ImageSha256 = identity.ImageSha256,
            IpBindingId = identity.IpBindingId,
            State = state.ToString(),
            CanRelease = false,
            Attempt = identity.Attempt,
            Revision = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        bool inserted = true;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ClusterDatabaseClient.IsUniqueViolation(exception))
        {
            inserted = false;
        }

        ProvisioningReceipt receipt = await GetAsync(identity.CreationId, cancellationToken) ?? throw new InvalidOperationException("The provisioning receipt is unavailable.");
        RequireMatch(receipt, name, identity.PlannedUuid, identity.ExpectedAgentId, identity.RequestFingerprint);
        if (!inserted && receipt.Attempt != 0
            && (receipt.Attempt != identity.Attempt || receipt.ImageVersionId != identity.ImageVersionId
                || receipt.ImageSha256 != identity.ImageSha256 || receipt.IpBindingId != identity.IpBindingId))
        {
            throw new InvalidOperationException("The immutable provisioning identity does not match its original receipt.");
        }

        return (receipt, inserted);
    }

    public async Task<ProvisioningReceipt> TransitionAsync(ProvisioningReceipt expected, ProvisioningReceiptState state, bool canRelease, string? error, string? deleteId, CancellationToken cancellationToken)
    {
        if (!IsAllowedTransition(expected.State, state) || error?.Length > 256
            || (canRelease && state is not (ProvisioningReceiptState.Failed or ProvisioningReceiptState.Terminated or ProvisioningReceiptState.Deleted)))
        {
            throw new InvalidOperationException("Invalid provisioning evidence transition.");
        }

        await using ClusterDbContext context = database.CreateContext();
        string before = expected.State.ToString();
        string after = state.ToString();
        int affected = await context.ProvisioningReceipts.Where(row => row.CreationId == expected.CreationId && row.Revision == expected.Revision && row.State == before)
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.State, after).SetProperty(row => row.CanRelease, canRelease)
                .SetProperty(row => row.Error, error).SetProperty(row => row.DeleteId, deleteId)
                .SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException("The provisioning receipt changed concurrently; no host action is permitted.");
        }

        return expected with { State = state, CanRelease = canRelease, Error = error, DeleteId = deleteId, Revision = checked(expected.Revision + 1) };
    }

    public async Task<ProvisioningReceipt> UpdateImageAsync(ProvisioningReceipt expected, string imageVersionId, string imageSha256, CancellationToken cancellationToken)
    {
        ProvisioningIdentity.RequireId(imageVersionId, nameof(imageVersionId));
        if (expected.State != ProvisioningReceiptState.Created || imageSha256.Length != 64 || !imageSha256.All(char.IsAsciiHexDigit))
        {
            throw new InvalidOperationException("Only active created receipts can update their reinstalled image identity.");
        }

        string normalizedHash = imageSha256.ToLowerInvariant();
        await using ClusterDbContext context = database.CreateContext();
        int affected = await context.ProvisioningReceipts.Where(row => row.CreationId == expected.CreationId && row.Revision == expected.Revision && row.State == "Created")
            .ExecuteUpdateAsync(
                update => update.SetProperty(row => row.ImageVersionId, imageVersionId)
                .SetProperty(row => row.ImageSha256, normalizedHash)
                .SetProperty(row => row.Revision, row => row.Revision + 1)
                .SetProperty(row => row.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException("The provisioning receipt changed concurrently during reinstall.");
        }

        return expected with { ImageVersionId = imageVersionId, ImageSha256 = normalizedHash, Revision = checked(expected.Revision + 1) };
    }

    public static void RequireMatch(ProvisioningReceipt receipt, string name, string uuid, string agentId, string? fingerprint = null)
    {
        if (receipt.Name != name || receipt.Uuid != uuid || receipt.AgentId != agentId
            || (fingerprint is not null && receipt.Fingerprint != fingerprint))
        {
            throw new InvalidOperationException("The provisioning receipt does not match the expected immutable identity.");
        }
    }

    private static bool IsAllowedTransition(ProvisioningReceiptState before, ProvisioningReceiptState after)
    {
        return (before, after) switch
        {
            (ProvisioningReceiptState.Received, ProvisioningReceiptState.Executing or ProvisioningReceiptState.Terminated) => true,
            (ProvisioningReceiptState.Executing, ProvisioningReceiptState.Created or ProvisioningReceiptState.Failed or ProvisioningReceiptState.Unknown or ProvisioningReceiptState.Terminated) => true,
            (ProvisioningReceiptState.Created, ProvisioningReceiptState.Unknown or ProvisioningReceiptState.Terminated or ProvisioningReceiptState.Deleting) => true,
            (ProvisioningReceiptState.Unknown or ProvisioningReceiptState.Failed, ProvisioningReceiptState.Terminated or ProvisioningReceiptState.Deleting) => true,
            (ProvisioningReceiptState.Terminated, ProvisioningReceiptState.Terminated or ProvisioningReceiptState.Unknown or ProvisioningReceiptState.Deleting) => true,
            (ProvisioningReceiptState.Deleting, ProvisioningReceiptState.Deleted or ProvisioningReceiptState.Unknown or ProvisioningReceiptState.Terminated) => true,
            _ => false,
        };
    }

    private static ProvisioningReceipt Read(ProvisioningReceiptRow row)
    {
        return new ProvisioningReceipt(
            row.CreationId,
            row.Uuid,
            row.Name,
            row.Fingerprint,
            row.AgentId,
            Enum.Parse<ProvisioningReceiptState>(row.State),
            row.CanRelease,
            checked((uint)row.Attempt),
            row.Error,
            row.DeleteId,
            row.Revision,
            row.ImageVersionId,
            row.ImageSha256,
            row.IpBindingId);
    }
}

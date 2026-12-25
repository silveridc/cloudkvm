using Cluster.Data.Context;
using Cluster.Data.Entity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Cluster.Persistence;

// Resources are immutable after preparation. Only the lifecycle status may advance.
public sealed record FullAdoptionResource(string Target, string Path, string Kind, string Format, bool Managed, bool CanResize, string Reason, string Identity);

public sealed record FullAdoptionManifest(string Uuid, string AdoptionId, string Name, string StorageFingerprint, IReadOnlyList<FullAdoptionResource> Resources, string Status = "prepared");

public interface IFullAdoptionStore
{
    Task<FullAdoptionManifest?> GetAsync(string uuid, CancellationToken cancellationToken);

    Task<FullAdoptionManifest?> FindByNameAsync(string name, CancellationToken cancellationToken);

    Task<FullAdoptionManifest> PrepareAsync(FullAdoptionManifest manifest, CancellationToken cancellationToken);

    Task SetStatusAsync(string uuid, string adoptionId, string expectedStatus, string status, CancellationToken cancellationToken);
}

public sealed class FullAdoptionStore(ClusterDatabaseClient database) : IFullAdoptionStore
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return database.MigrateAsync(cancellationToken);
    }

    public async Task<FullAdoptionManifest?> GetAsync(string uuid, CancellationToken cancellationToken)
    {
        string key = Guid.Parse(uuid).ToString("D");
        await using ClusterDbContext context = database.CreateContext();
        return Read(await context.FullAdoptions.AsNoTracking().SingleOrDefaultAsync(row => row.Uuid == key, cancellationToken));
    }

    public async Task<FullAdoptionManifest?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        return Read(await context.FullAdoptions.AsNoTracking().Where(row => row.Name == name).OrderByDescending(row => row.CreatedAt).FirstOrDefaultAsync(cancellationToken));
    }

    public async Task<FullAdoptionManifest> PrepareAsync(FullAdoptionManifest manifest, CancellationToken cancellationToken)
    {
        await using ClusterDbContext context = database.CreateContext();
        DateTime now = DateTime.UtcNow;
        context.FullAdoptions.Add(new FullAdoptionRow
        {
            Uuid = manifest.Uuid,
            AdoptionId = manifest.AdoptionId,
            Name = manifest.Name,
            StorageFingerprint = manifest.StorageFingerprint,
            ResourcesJson = JsonSerializer.Serialize(manifest.Resources),
            Status = "prepared",
            CreatedAt = now,
            UpdatedAt = now,
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ClusterDatabaseClient.IsUniqueViolation(exception))
        {
            context.ChangeTracker.Clear();
        }

        FullAdoptionManifest stored = await GetAsync(manifest.Uuid, cancellationToken) ?? throw new InvalidOperationException("The full adoption manifest could not be verified.");
        if (stored.Uuid != manifest.Uuid || stored.Name != manifest.Name || stored.StorageFingerprint != manifest.StorageFingerprint
            || !stored.Resources.OrderBy(resource => resource.Target, StringComparer.Ordinal).ThenBy(resource => resource.Path, StringComparer.Ordinal)
                .SequenceEqual(manifest.Resources.OrderBy(resource => resource.Target, StringComparer.Ordinal).ThenBy(resource => resource.Path, StringComparer.Ordinal))
            || stored.Status is not ("prepared" or "active"))
        {
            throw new InvalidOperationException("An immutable adoption manifest already exists for this UUID with different storage or lifecycle state.");
        }

        return stored;
    }

    public async Task SetStatusAsync(string uuid, string adoptionId, string expectedStatus, string status, CancellationToken cancellationToken)
    {
        if ((expectedStatus, status) is not (("prepared", "active") or ("active", "deleting") or ("deleting", "deleted") or ("active", "recycled") or ("recycled", "active") or ("recycled", "deleting")))
        {
            throw new InvalidOperationException("The full adoption lifecycle transition is invalid.");
        }

        await using ClusterDbContext context = database.CreateContext();
        await context.FullAdoptions.Where(row => row.Uuid == uuid && row.AdoptionId == adoptionId && row.Status == expectedStatus)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status).SetProperty(row => row.UpdatedAt, DateTime.UtcNow), cancellationToken);
        FullAdoptionManifest current = await GetAsync(uuid, cancellationToken) ?? throw new InvalidOperationException("The full adoption manifest is unavailable.");
        if (current.AdoptionId != adoptionId || current.Status != status)
        {
            throw new InvalidOperationException("The full adoption lifecycle state changed concurrently.");
        }
    }

    private static FullAdoptionManifest? Read(FullAdoptionRow? row)
    {
        if (row is null)
        {
            return null;
        }

        FullAdoptionResource[] resources = JsonSerializer.Deserialize<FullAdoptionResource[]>(row.ResourcesJson) ?? throw new InvalidOperationException("The full adoption manifest is invalid.");
        return new FullAdoptionManifest(row.Uuid, row.AdoptionId, row.Name, row.StorageFingerprint, resources, row.Status);
    }
}

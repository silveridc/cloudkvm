using Cluster.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Cluster.Data.Context;

public sealed class ClusterDbContext(DbContextOptions<ClusterDbContext> options)
    : DbContext(options)
{
    public DbSet<AgentIdentityRow> AgentIdentities => Set<AgentIdentityRow>();

    public DbSet<FullAdoptionRow> FullAdoptions => Set<FullAdoptionRow>();

    public DbSet<ImageTransferLockRow> ImageTransferLocks => Set<ImageTransferLockRow>();

    public DbSet<ImageReceiptRow> ImageReceipts => Set<ImageReceiptRow>();

    public DbSet<ProvisioningReceiptRow> ProvisioningReceipts => Set<ProvisioningReceiptRow>();

    public DbSet<InventoryRow> Inventories => Set<InventoryRow>();

    public DbSet<InventoryImageRow> InventoryImages => Set<InventoryImageRow>();

    public DbSet<ExecutionRow> Executions => Set<ExecutionRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_bin");
        modelBuilder.Entity<ImageTransferLockRow>().HasData(new ImageTransferLockRow { Id = 1 });

        modelBuilder.Entity<AgentIdentityRow>(entity =>
        {
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.AgentId).HasDatabaseName("agent_id").IsUnique();
        });

        modelBuilder.Entity<FullAdoptionRow>(entity =>
        {
            entity.Property(row => row.Uuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AdoptionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Name).HasCharSet("utf8mb4").UseCollation("utf8mb4_bin");
            entity.Property(row => row.StorageFingerprint).HasCharSet("ascii");
            entity.HasIndex(row => row.AdoptionId).HasDatabaseName("adoption_id").IsUnique();
            entity.HasIndex(row => new { row.Name, row.CreatedAt }).HasDatabaseName("name_created");
        });

        modelBuilder.Entity<ImageReceiptRow>(entity =>
        {
            entity.Property(row => row.UploadId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AttemptId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VersionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.AttemptId).HasDatabaseName("attempt_id").IsUnique();
        });

        modelBuilder.Entity<InventoryImageRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.File).HasCharSet("utf8mb4").UseCollation("utf8mb4_bin");
        });

        modelBuilder.Entity<ProvisioningReceiptRow>(entity =>
        {
            entity.Property(row => row.CreationId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Uuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Name).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Fingerprint).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ImageVersionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ImageSha256).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.IpBindingId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.DeleteId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.Name).HasDatabaseName("provisioning_name");
            entity.HasIndex(row => row.Uuid).HasDatabaseName("provisioning_uuid").IsUnique();
        });

        foreach (IMutableEntityType entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (IMutableProperty property in entity.FindPrimaryKey()!.Properties)
            {
                property.ValueGenerated = ValueGenerated.Never;
            }
        }

        modelBuilder.Entity<ExecutionRow>().Property(row => row.Id).ValueGeneratedOnAdd();
    }
}

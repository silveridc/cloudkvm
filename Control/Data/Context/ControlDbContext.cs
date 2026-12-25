using Control.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Linq.Expressions;

namespace Control.Data.Context;

public sealed class ControlDbContext(DbContextOptions<ControlDbContext> options) : DbContext(options)
{
    public DbSet<AccessLockRow> AccessLocks => Set<AccessLockRow>();

    public DbSet<AdminUserRow> AdminUsers => Set<AdminUserRow>();

    public DbSet<AdminSessionRow> AdminSessions => Set<AdminSessionRow>();

    public DbSet<AuditEventRow> AuditEvents => Set<AuditEventRow>();

    public DbSet<AuditReceiptRow> AuditReceipts => Set<AuditReceiptRow>();

    public DbSet<AdminRoleRow> AdminRoles => Set<AdminRoleRow>();

    public DbSet<AdminUserRoleRow> AdminUserRoles => Set<AdminUserRoleRow>();

    public DbSet<AdminResourceScopeRow> AdminResourceScopes => Set<AdminResourceScopeRow>();

    public DbSet<ImageLockRow> ImageLocks => Set<ImageLockRow>();

    public DbSet<ImageVersionRow> ImageVersions => Set<ImageVersionRow>();

    public DbSet<ImageReplicaRow> ImageReplicas => Set<ImageReplicaRow>();

    public DbSet<ImageUploadRow> ImageUploads => Set<ImageUploadRow>();

    public DbSet<IpamLockRow> IpamLocks => Set<IpamLockRow>();

    public DbSet<IpamPoolRow> IpamPools => Set<IpamPoolRow>();

    public DbSet<IpamPoolNodeRow> IpamPoolNodes => Set<IpamPoolNodeRow>();

    public DbSet<IpamAddressRow> IpamAddresses => Set<IpamAddressRow>();

    public DbSet<CreationIntentRow> CreationIntents => Set<CreationIntentRow>();

    public DbSet<IpamBindingRow> IpamBindings => Set<IpamBindingRow>();

    public DbSet<ResourceLockRow> ResourceLocks => Set<ResourceLockRow>();

    public DbSet<ResourceSettingRow> ResourceSettings => Set<ResourceSettingRow>();

    public DbSet<RegionRow> Regions => Set<RegionRow>();

    public DbSet<NodeGroupRow> NodeGroups => Set<NodeGroupRow>();

    public DbSet<NodeRow> Nodes => Set<NodeRow>();

    public DbSet<ImageCatalogRow> ImageCatalog => Set<ImageCatalogRow>();

    public DbSet<VmMetadataRow> VmMetadata => Set<VmMetadataRow>();

    public DbSet<VmMetricsMinuteRow> VmMetricsMinutes => Set<VmMetricsMinuteRow>();

    public DbSet<VmRecycleBinRow> VmRecycleBin => Set<VmRecycleBinRow>();

    public DbSet<VmBackupPolicyRow> VmBackupPolicies => Set<VmBackupPolicyRow>();

    public DbSet<VmBackupRecordRow> VmBackups => Set<VmBackupRecordRow>();

    public DbSet<BandwidthTemplateRow> BandwidthTemplates => Set<BandwidthTemplateRow>();

    public DbSet<FloatingIpRow> FloatingIps => Set<FloatingIpRow>();

    public DbSet<VmFirewallRuleRow> VmFirewallRules => Set<VmFirewallRuleRow>();

    public DbSet<HaPolicyRow> HaPolicies => Set<HaPolicyRow>();

    public DbSet<ReplicationJobRow> ReplicationJobs => Set<ReplicationJobRow>();

    public DbSet<AlertRuleRow> AlertRules => Set<AlertRuleRow>();

    public DbSet<AlertEventRow> AlertEvents => Set<AlertEventRow>();

    public DbSet<ApiTokenRow> ApiTokens => Set<ApiTokenRow>();

    public DbSet<UserTotpRow> UserTotps => Set<UserTotpRow>();

    public DbSet<NodeAgentRow> NodeAgents => Set<NodeAgentRow>();

    public Task LockAccessAsync(CancellationToken cancellationToken = default)
    {
        return LockSingletonAsync(AccessLocks.Where(row => row.Id == 1), row => row.Id, cancellationToken);
    }

    public Task LockResourcesAsync(CancellationToken cancellationToken = default)
    {
        return LockSingletonAsync(ResourceLocks.Where(row => row.Id == 1), row => row.Id, cancellationToken);
    }

    public Task LockImagesAsync(CancellationToken cancellationToken = default)
    {
        return LockSingletonAsync(ImageLocks.Where(row => row.Id == 1), row => row.Id, cancellationToken);
    }

    public Task LockIpamAsync(CancellationToken cancellationToken = default)
    {
        return LockSingletonAsync(IpamLocks.Where(row => row.Id == 1), row => row.Id, cancellationToken);
    }

    private async Task LockSingletonAsync<TEntity, TKey>(IQueryable<TEntity> rows, Expression<Func<TEntity, TKey>> key, CancellationToken cancellationToken)
        where TEntity : class
    {
        if (Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A serialization lock requires an active transaction.");
        }

        // InnoDB locks the matched row until commit. UseAffectedRows=false reports matches even if the value is unchanged.
        int matched = await rows.ExecuteUpdateAsync(update => update.SetProperty(key, key), cancellationToken);
        if (matched != 1)
        {
            throw new InvalidOperationException($"The {typeof(TEntity).Name} serialization row is missing.");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_bin");
        modelBuilder.Entity<AccessLockRow>().HasData(new AccessLockRow { Id = 1 });
        modelBuilder.Entity<ResourceLockRow>().HasData(new ResourceLockRow { Id = 1 });
        modelBuilder.Entity<ImageLockRow>().HasData(new ImageLockRow { Id = 1 });
        modelBuilder.Entity<IpamLockRow>().HasData(new IpamLockRow { Id = 1 });

        modelBuilder.Entity<AccessLockRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
        });

        modelBuilder.Entity<AdminUserRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.UserName).HasCharSet("utf8mb4").UseCollation("utf8mb4_bin");
            entity.Property(row => row.Role).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.PasswordHash).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.FailCount).HasDefaultValue(0);
            entity.HasIndex(row => row.UserName).HasDatabaseName("uq_kvm_admin_users_name").IsUnique();
            entity.ToTable(table => table.HasCheckConstraint("chk_kvm_admin_users_role", "role IN ('administrator','operator','reader')"));
            entity.ToTable(table => table.HasCheckConstraint("chk_kvm_admin_users_revision", "revision > 0"));
        });

        modelBuilder.Entity<AdminSessionRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Hash).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.UserId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.UserId).HasDatabaseName("ix_kvm_admin_sessions_user");
            entity.HasIndex(row => row.Expires).HasDatabaseName("ix_kvm_admin_sessions_expiry");
            entity.HasOne<AdminUserRow>().WithMany().HasForeignKey(row => row.UserId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_kvm_admin_sessions_user");
        });

        modelBuilder.Entity<AuditEventRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.HasIndex(row => new { row.EventTime, row.Id }).HasDatabaseName("ix_audit_events_time_id");
            entity.HasIndex(row => row.ActorId).HasDatabaseName("ix_audit_events_actor");
        });

        modelBuilder.Entity<AuditReceiptRow>(entity =>
        {
            entity.Property(row => row.EventKey).HasCharSet("ascii").UseCollation("ascii_bin");
        });

        modelBuilder.Entity<AdminRoleRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Name).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.Name).HasDatabaseName("uq_kvm_admin_roles_name").IsUnique();
            entity.ToTable(table => table.HasCheckConstraint("chk_kvm_admin_roles_revision", "revision > 0"));
        });

        modelBuilder.Entity<AdminUserRoleRow>(entity =>
        {
            entity.Property(row => row.UserId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.CustomRoleId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.CustomRoleId).HasDatabaseName("ix_kvm_admin_user_roles_role");
            entity.HasOne<AdminUserRow>().WithMany().HasForeignKey(row => row.UserId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_kvm_admin_user_roles_user");
            entity.HasOne<AdminRoleRow>().WithMany().HasForeignKey(row => row.CustomRoleId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_kvm_admin_user_roles_role");
        });

        modelBuilder.Entity<AdminResourceScopeRow>(entity =>
        {
            entity.Property(row => row.UserId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<AdminUserRow>().WithMany().HasForeignKey(row => row.UserId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_kvm_admin_resource_scopes_user");
        });

        modelBuilder.Entity<ResourceLockRow>(entity =>
        {
        });

        modelBuilder.Entity<ResourceSettingRow>(entity =>
        {
        });

        modelBuilder.Entity<RegionRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.NormalizedName).HasDatabaseName("normalized_name").IsUnique();
        });

        modelBuilder.Entity<NodeGroupRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.RegionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.NormalizedName).HasDatabaseName("normalized_name").IsUnique();
            entity.HasOne<RegionRow>().WithMany().HasForeignKey(row => row.RegionId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_group_region");
        });

        modelBuilder.Entity<NodeRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Name).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.Name).HasDatabaseName("name").IsUnique();
            entity.Property(row => row.RegionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.GroupId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<RegionRow>().WithMany().HasForeignKey(row => row.RegionId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_node_region");
            entity.HasOne<NodeGroupRow>().WithMany().HasForeignKey(row => row.GroupId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_node_group");
        });

        modelBuilder.Entity<ImageCatalogRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.FileName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.FileName).HasDatabaseName("file_name").IsUnique();
        });

        modelBuilder.Entity<VmMetadataRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_vm_metadata_node");
        });

        modelBuilder.Entity<VmMetricsMinuteRow>(entity =>
        {
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.MinuteUtc, row.NodeId }).HasDatabaseName("ix_vm_metrics_minute_node");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_vm_metrics_node");
        });

        modelBuilder.Entity<NodeAgentRow>(entity =>
        {
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_node_agent_node");
        });

        modelBuilder.Entity<ImageLockRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
        });

        modelBuilder.Entity<ImageVersionRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.VersionId).HasCharSet("ascii").UseCollation("ascii_bin");
        });

        modelBuilder.Entity<ImageReplicaRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.VersionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<ImageVersionRow>().WithMany().HasForeignKey(row => row.VersionId).HasPrincipalKey(row => row.VersionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_img_replica_version");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_img_replica_node");
        });

        modelBuilder.Entity<ImageUploadRow>(entity =>
        {
            entity.UseCollation("utf8mb4_0900_ai_ci");
            entity.Property(row => row.UploadId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VersionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.ScopeHash).HasDatabaseName("scope_hash").IsUnique();
            entity.Property(row => row.CommitAuthorized).HasDefaultValue(false);
            entity.HasOne<ImageVersionRow>().WithMany().HasForeignKey(row => row.VersionId).HasPrincipalKey(row => row.VersionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_img_upload_version");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_img_upload_node");
        });

        modelBuilder.Entity<IpamLockRow>(entity =>
        {
        });

        modelBuilder.Entity<IpamPoolRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Cidr).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.ToTable(table => table.HasCheckConstraint("chk_ipam_pool_range", "first_address>=0 AND last_address<=4294967295 AND first_address<=last_address"));
        });

        modelBuilder.Entity<IpamPoolNodeRow>(entity =>
        {
            entity.Property(row => row.PoolId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Bridge).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<IpamPoolRow>().WithMany().HasForeignKey(row => row.PoolId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_pn_pool");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_pn_node");
        });

        modelBuilder.Entity<IpamAddressRow>(entity =>
        {
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.PoolId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.AddressValue).HasDatabaseName("address_value").IsUnique();
            entity.Property(row => row.Address).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.Address).HasDatabaseName("address").IsUnique();
            entity.Property(row => row.BindingId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<IpamPoolRow>().WithMany().HasForeignKey(row => row.PoolId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_address_pool");
            entity.ToTable(table => table.HasCheckConstraint("chk_ipam_address_value", "address_value>=0 AND address_value<=4294967295"));
        });

        modelBuilder.Entity<CreationIntentRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.CreationId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.CreationId).HasDatabaseName("creation_id").IsUnique();
            entity.Property(row => row.PlannedUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.PlannedUuid).HasDatabaseName("planned_uuid").IsUnique();
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ActorId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Action).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.IdempotencyKey).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Fingerprint).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ImageVersionId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ImageHash).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Mac).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.BindingId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.ActorId, row.NodeId, row.Action, row.IdempotencyKey }).HasDatabaseName("uq_creation_scope").IsUnique();
            entity.HasIndex(row => new { row.ActorId, row.State }).HasDatabaseName("ix_creation_actor_state");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_creation_node");
        });

        modelBuilder.Entity<IpamBindingRow>(entity =>
        {
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.IntentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.IntentId).HasDatabaseName("intent_id").IsUnique();
            entity.Property(row => row.PoolId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AddressId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasOne<CreationIntentRow>().WithMany().HasForeignKey(row => row.IntentId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_binding_intent");
            entity.HasOne<IpamPoolRow>().WithMany().HasForeignKey(row => row.PoolId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_binding_pool");
            entity.HasOne<IpamAddressRow>().WithMany().HasForeignKey(row => row.AddressId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ipam_binding_address");
        });

        modelBuilder.Entity<VmRecycleBinRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.CreationId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.IntentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.IpBindingId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.PrimaryIp).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.OwnershipKind).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ActorId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.CorrelationId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.ManifestSha256).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.State }).HasDatabaseName("ix_recycle_node_state");
            entity.HasIndex(row => new { row.State, row.ExpiresAt }).HasDatabaseName("ix_recycle_state_expires");
            entity.HasIndex(row => new { row.VmUuid, row.State }).HasDatabaseName("ix_recycle_uuid_state");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_recycle_node");
        });

        modelBuilder.Entity<VmBackupPolicyRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.LastStatus).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.VmUuid }).HasDatabaseName("uq_backup_policy_node_uuid").IsUnique();
            entity.HasIndex(row => new { row.Enabled, row.NextRunAt }).HasDatabaseName("ix_backup_policy_due");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_backup_policy_node");
        });

        modelBuilder.Entity<VmBackupRecordRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.AgentId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.PolicyId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.DiskSha256).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.CorrelationId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.VmUuid, row.State }).HasDatabaseName("ix_backup_node_uuid_state");
            entity.HasIndex(row => new { row.State, row.ExpiresAt }).HasDatabaseName("ix_backup_state_expires");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_backup_node");
        });

        modelBuilder.Entity<BandwidthTemplateRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.Name }).HasDatabaseName("uq_bw_template_node_name").IsUnique();
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_bw_template_node");
        });

        modelBuilder.Entity<FloatingIpRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Address).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.Address }).HasDatabaseName("uq_floating_ip_node_addr").IsUnique();
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_floating_ip_node");
        });

        modelBuilder.Entity<VmFirewallRuleRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Direction).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Protocol).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.PortRange).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Cidr).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Action).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.VmUuid, row.Priority }).HasDatabaseName("ix_fw_node_uuid_priority");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_fw_node");
        });

        modelBuilder.Entity<HaPolicyRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.VmUuid }).HasDatabaseName("uq_ha_node_uuid").IsUnique();
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_ha_node");
        });

        modelBuilder.Entity<ReplicationJobRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmUuid).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.VmName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.TargetNode).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.LastStatus).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.NodeId, row.VmUuid }).HasDatabaseName("ix_repl_node_uuid");
            entity.HasOne<NodeRow>().WithMany().HasForeignKey(row => row.NodeId).HasPrincipalKey(row => row.Id).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_repl_node");
        });

        modelBuilder.Entity<AlertRuleRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Metric).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeFilter).HasCharSet("ascii").UseCollation("ascii_bin");
        });

        modelBuilder.Entity<AlertEventRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.RuleId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.NodeName).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.Metric).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.State).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => new { row.RuleId, row.NodeName, row.State }).HasDatabaseName("ix_alert_event_lookup");
        });

        modelBuilder.Entity<ApiTokenRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.Id).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.OwnerUserId).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.TokenPrefix).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.Property(row => row.TokenHash).HasCharSet("ascii").UseCollation("ascii_bin");
            entity.HasIndex(row => row.TokenHash).HasDatabaseName("uq_api_token_hash").IsUnique();
            entity.HasIndex(row => row.OwnerUserId).HasDatabaseName("ix_api_token_owner");
        });

        modelBuilder.Entity<UserTotpRow>(entity =>
        {
            entity.UseCollation("utf8mb4_bin");
            entity.Property(row => row.UserId).HasCharSet("ascii").UseCollation("ascii_bin");
        });

        foreach (IMutableEntityType entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (IMutableProperty property in entity.FindPrimaryKey()!.Properties)
            {
                property.ValueGenerated = ValueGenerated.Never;
            }
        }

        modelBuilder.Entity<AuditEventRow>().Property(row => row.Id).ValueGeneratedOnAdd();
    }
}

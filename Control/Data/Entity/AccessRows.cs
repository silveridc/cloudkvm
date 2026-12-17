using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_admin_access_lock")]
[PrimaryKey(nameof(Id))]
public sealed class AccessLockRow
{
    [Column("id", TypeName = "tinyint")]
    public sbyte Id { get; set; }
}

[Table("kvm_admin_users")]
[PrimaryKey(nameof(Id))]
public sealed class AdminUserRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("user_name", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string UserName { get; set; } = string.Empty;

    [Column("display_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string DisplayName { get; set; } = string.Empty;

    [Column("role", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Role { get; set; } = string.Empty;

    [Column("all_nodes", TypeName = "tinyint(1)")]
    public bool AllNodes { get; set; }

    [Column("nodes_json", TypeName = "json")]
    public string NodesJson { get; set; } = string.Empty;

    [Column("password_hash", TypeName = "varchar(512)")]
    [MaxLength(512)]
    public string PasswordHash { get; set; } = string.Empty;

    [Column("enabled", TypeName = "tinyint(1)")]
    public bool Enabled { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }

    [Column("fail_count", TypeName = "int")]
    public int FailCount { get; set; }

    [Column("locked_until", TypeName = "datetime(6)")]
    public DateTime? LockedUntil { get; set; }
}

[Table("kvm_admin_sessions")]
[PrimaryKey(nameof(Hash))]
public sealed class AdminSessionRow
{
    [Column("hash", TypeName = "char")]
    [MaxLength(64)]
    public string Hash { get; set; } = string.Empty;

    [Column("user_id", TypeName = "char")]
    [MaxLength(32)]
    public string UserId { get; set; } = string.Empty;

    [Column("expires", TypeName = "datetime(6)")]
    public DateTime Expires { get; set; }

    [Column("created", TypeName = "datetime(6)")]
    public DateTime Created { get; set; }
}

[Table("audit_events")]
[PrimaryKey(nameof(Id))]
public sealed class AuditEventRow
{
    [Column("id", TypeName = "bigint")]
    public long Id { get; set; }

    [Column("event_time", TypeName = "datetime(6)")]
    public DateTime EventTime { get; set; }

    [Column("actor_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string ActorId { get; set; } = string.Empty;

    [Column("actor_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string ActorName { get; set; } = string.Empty;

    [Column("action", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string Action { get; set; } = string.Empty;

    [Column("target", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string Target { get; set; } = string.Empty;

    [Column("outcome", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Outcome { get; set; } = string.Empty;

    [Column("node", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string? Node { get; set; }

    [Column("operation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? OperationId { get; set; }

    [Column("correlation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? CorrelationId { get; set; }

    [Column("changes_json", TypeName = "json")]
    public string? ChangesJson { get; set; }
}

[Table("kvm_audit_receipts")]
[PrimaryKey(nameof(EventKey))]
public sealed class AuditReceiptRow
{
    [Column("event_key", TypeName = "char")]
    [MaxLength(64)]
    public string EventKey { get; set; } = string.Empty;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }
}

[Table("kvm_admin_roles")]
[PrimaryKey(nameof(Id))]
public sealed class AdminRoleRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    [Column("display_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string DisplayName { get; set; } = string.Empty;

    [Column("description", TypeName = "varchar(1000)")]
    [MaxLength(1000)]
    public string Description { get; set; } = string.Empty;

    [Column("permissions_json", TypeName = "json")]
    public string PermissionsJson { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_admin_user_roles")]
[PrimaryKey(nameof(UserId))]
public sealed class AdminUserRoleRow
{
    [Column("user_id", TypeName = "char")]
    [MaxLength(32)]
    public string UserId { get; set; } = string.Empty;

    [Column("custom_role_id", TypeName = "char")]
    [MaxLength(32)]
    public string CustomRoleId { get; set; } = string.Empty;
}

[Table("kvm_admin_resource_scopes")]
[PrimaryKey(nameof(UserId))]
public sealed class AdminResourceScopeRow
{
    [Column("user_id", TypeName = "char")]
    [MaxLength(32)]
    public string UserId { get; set; } = string.Empty;

    [Column("all_ip_pools", TypeName = "tinyint(1)")]
    public bool AllIpPools { get; set; }

    [Column("ip_pool_ids_json", TypeName = "json")]
    public string IpPoolIdsJson { get; set; } = string.Empty;

    [Column("all_image_versions", TypeName = "tinyint(1)")]
    public bool AllImageVersions { get; set; }

    [Column("image_version_ids_json", TypeName = "json")]
    public string ImageVersionIdsJson { get; set; } = string.Empty;
}

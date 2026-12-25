using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_vm_recycle_bin")]
[PrimaryKey(nameof(Id))]
public sealed class VmRecycleBinRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("node_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string NodeName { get; set; } = string.Empty;

    [Column("agent_id", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string AgentId { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("creation_id", TypeName = "char")]
    [MaxLength(32)]
    public string? CreationId { get; set; }

    [Column("intent_id", TypeName = "char")]
    [MaxLength(32)]
    public string? IntentId { get; set; }

    [Column("ip_binding_id", TypeName = "char")]
    [MaxLength(32)]
    public string? IpBindingId { get; set; }

    [Column("primary_ip", TypeName = "varchar(15)")]
    [MaxLength(15)]
    public string? PrimaryIp { get; set; }

    [Column("ownership_kind", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string OwnershipKind { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string State { get; set; } = string.Empty;

    [Column("retention_days", TypeName = "int")]
    public int RetentionDays { get; set; }

    [Column("recycled_at", TypeName = "datetime(6)")]
    public DateTime RecycledAt { get; set; }

    [Column("expires_at", TypeName = "datetime(6)")]
    public DateTime ExpiresAt { get; set; }

    [Column("restored_at", TypeName = "datetime(6)")]
    public DateTime? RestoredAt { get; set; }

    [Column("purged_at", TypeName = "datetime(6)")]
    public DateTime? PurgedAt { get; set; }

    [Column("actor_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string ActorId { get; set; } = string.Empty;

    [Column("actor_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string ActorName { get; set; } = string.Empty;

    [Column("correlation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string CorrelationId { get; set; } = string.Empty;

    [Column("manifest_sha256", TypeName = "char")]
    [MaxLength(64)]
    public string? ManifestSha256 { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_vm_backup_policies")]
[PrimaryKey(nameof(Id))]
public sealed class VmBackupPolicyRow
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

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("enabled")]
    public bool Enabled { get; set; }

    [Column("interval_hours", TypeName = "int")]
    public int IntervalHours { get; set; }

    [Column("retention_count", TypeName = "int")]
    public int RetentionCount { get; set; }

    [Column("retention_days", TypeName = "int")]
    public int RetentionDays { get; set; }

    [Column("next_run_at", TypeName = "datetime(6)")]
    public DateTime NextRunAt { get; set; }

    [Column("last_run_at", TypeName = "datetime(6)")]
    public DateTime? LastRunAt { get; set; }

    [Column("last_status", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string? LastStatus { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_vm_backups")]
[PrimaryKey(nameof(Id))]
public sealed class VmBackupRecordRow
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

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("policy_id", TypeName = "char")]
    [MaxLength(32)]
    public string? PolicyId { get; set; }

    [Column("description", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string Description { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string State { get; set; } = string.Empty;

    [Column("size_bytes", TypeName = "bigint")]
    public long SizeBytes { get; set; }

    [Column("disk_sha256", TypeName = "char")]
    [MaxLength(64)]
    public string DiskSha256 { get; set; } = string.Empty;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("expires_at", TypeName = "datetime(6)")]
    public DateTime? ExpiresAt { get; set; }

    [Column("actor_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string ActorName { get; set; } = string.Empty;

    [Column("correlation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string CorrelationId { get; set; } = string.Empty;
}

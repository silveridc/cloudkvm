using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_image_lock")]
[PrimaryKey(nameof(Id))]
public sealed class ImageLockRow
{
    [Column("id", TypeName = "int")]
    public int Id { get; set; }
}

[Table("kvm_image_versions")]
[PrimaryKey(nameof(VersionId))]
public sealed class ImageVersionRow
{
    [Column("version_id", TypeName = "char")]
    [MaxLength(32)]
    public string VersionId { get; set; } = string.Empty;

    [Column("enabled", TypeName = "tinyint(1)")]
    public bool Enabled { get; set; }

    [Column("state", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string State { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("payload", TypeName = "longtext")]
    public string Payload { get; set; } = string.Empty;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_image_replicas")]
[PrimaryKey(nameof(VersionId), nameof(NodeId))]
public sealed class ImageReplicaRow
{
    [Column("version_id", TypeName = "char")]
    [MaxLength(32)]
    public string VersionId { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("agent_id", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string AgentId { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string State { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("payload", TypeName = "longtext")]
    public string Payload { get; set; } = string.Empty;

    [Column("observed_at", TypeName = "datetime(6)")]
    public DateTime ObservedAt { get; set; }
}

[Table("kvm_image_uploads")]
[PrimaryKey(nameof(UploadId))]
public sealed class ImageUploadRow
{
    [Column("upload_id", TypeName = "char")]
    [MaxLength(32)]
    public string UploadId { get; set; } = string.Empty;

    [Column("version_id", TypeName = "char")]
    [MaxLength(32)]
    public string VersionId { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("actor_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string ActorId { get; set; } = string.Empty;

    [Column("scope_hash", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string ScopeHash { get; set; } = string.Empty;

    [Column("fingerprint", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string State { get; set; } = string.Empty;

    [Column("size_bytes", TypeName = "bigint")]
    public long SizeBytes { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("commit_authorized", TypeName = "tinyint(1)")]
    public bool CommitAuthorized { get; set; }

    [Column("evidence_json", TypeName = "longtext")]
    public string? EvidenceJson { get; set; }

    [Column("payload", TypeName = "longtext")]
    public string Payload { get; set; } = string.Empty;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

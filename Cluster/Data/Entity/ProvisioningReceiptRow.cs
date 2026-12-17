using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Cluster.Data.Entity;

[Table("kvm_cluster_provisioning_receipts")]
[PrimaryKey(nameof(CreationId))]
public sealed class ProvisioningReceiptRow
{
    [Column("creation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string CreationId { get; set; } = string.Empty;

    [Column("uuid", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string Uuid { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string Name { get; set; } = string.Empty;

    [Column("fingerprint", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    [Column("agent_id", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string AgentId { get; set; } = string.Empty;

    [Column("image_version_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string ImageVersionId { get; set; } = string.Empty;

    [Column("image_sha256", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string ImageSha256 { get; set; } = string.Empty;

    [Column("ip_binding_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string IpBindingId { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string State { get; set; } = string.Empty;

    [Column("can_release", TypeName = "tinyint(1)")]
    public bool CanRelease { get; set; }

    [Column("attempt", TypeName = "bigint")]
    public long Attempt { get; set; }

    [Column("error", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string? Error { get; set; }

    [Column("delete_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? DeleteId { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

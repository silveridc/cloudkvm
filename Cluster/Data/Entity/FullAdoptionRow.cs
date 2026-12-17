using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Cluster.Data.Entity;

[Table("kvm_cluster_full_adoptions")]
[PrimaryKey(nameof(Uuid))]
public sealed class FullAdoptionRow
{
    [Column("uuid", TypeName = "char")]
    [MaxLength(36)]
    public string Uuid { get; set; } = string.Empty;

    [Column("adoption_id", TypeName = "char")]
    [MaxLength(36)]
    public string AdoptionId { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string Name { get; set; } = string.Empty;

    [Column("storage_fingerprint", TypeName = "char")]
    [MaxLength(64)]
    public string StorageFingerprint { get; set; } = string.Empty;

    [Column("resources_json", TypeName = "longtext")]
    public string ResourcesJson { get; set; } = string.Empty;

    [Column("status", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string Status { get; set; } = string.Empty;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

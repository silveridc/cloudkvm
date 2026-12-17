using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Cluster.Data.Entity;

[Table("kvm_cluster_inventory")]
[PrimaryKey(nameof(Id))]
public sealed class InventoryRow
{
    [Column("id", TypeName = "tinyint unsigned")]
    public byte Id { get; set; }

    [Column("observed_at", TypeName = "datetime(6)")]
    public DateTime ObservedAt { get; set; }

    [Column("snapshot_json", TypeName = "longtext")]
    public string SnapshotJson { get; set; } = string.Empty;
}

[Table("kvm_cluster_images")]
[PrimaryKey(nameof(File))]
public sealed class InventoryImageRow
{
    [Column("file", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string File { get; set; } = string.Empty;

    [Column("size", TypeName = "bigint unsigned")]
    public ulong Size { get; set; }

    [Column("modified", TypeName = "datetime(6)")]
    public DateTime Modified { get; set; }

    [Column("virtual_size", TypeName = "bigint unsigned")]
    public ulong? VirtualSize { get; set; }

    [Column("header", TypeName = "tinyint(1)")]
    public bool Header { get; set; }

    [Column("last_seen", TypeName = "datetime(6)")]
    public DateTime LastSeen { get; set; }
}

[Table("kvm_cluster_executions")]
[PrimaryKey(nameof(Id))]
public sealed class ExecutionRow
{
    [Column("id", TypeName = "bigint")]
    public long Id { get; set; }

    [Column("method", TypeName = "varchar(160)")]
    [MaxLength(160)]
    public string Method { get; set; } = string.Empty;

    [Column("resource", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string Resource { get; set; } = string.Empty;

    [Column("correlation", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string Correlation { get; set; } = string.Empty;

    [Column("started_at", TypeName = "datetime(6)")]
    public DateTime StartedAt { get; set; }

    [Column("completed_at", TypeName = "datetime(6)")]
    public DateTime? CompletedAt { get; set; }

    [Column("status", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Status { get; set; } = string.Empty;
}

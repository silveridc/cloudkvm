using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_vm_metrics_minutes")]
[PrimaryKey(nameof(NodeId), nameof(VmUuid), nameof(MinuteUtc))]
public sealed class VmMetricsMinuteRow
{
    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("minute_utc", TypeName = "datetime")]
    public DateTime MinuteUtc { get; set; }

    [Column("sampled_at_utc", TypeName = "datetime(3)")]
    [ConcurrencyCheck]
    public DateTime SampledAtUtc { get; set; }

    [Column("cpu_usage_ratio")]
    public double? CpuUsageRatio { get; set; }

    [Column("memory_used_bytes")]
    public ulong? MemoryUsedBytes { get; set; }

    [Column("rx_bytes_per_second")]
    public double? RxBytesPerSecond { get; set; }

    [Column("tx_bytes_per_second")]
    public double? TxBytesPerSecond { get; set; }

    [Column("read_bytes_per_second")]
    public double? ReadBytesPerSecond { get; set; }

    [Column("write_bytes_per_second")]
    public double? WriteBytesPerSecond { get; set; }

    [Column("read_iops")]
    public double? ReadIops { get; set; }

    [Column("write_iops")]
    public double? WriteIops { get; set; }
}

using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_bandwidth_templates")]
[PrimaryKey(nameof(Id))]
public sealed class BandwidthTemplateRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    [Column("inbound_mbps")]
    public ulong? InboundMbps { get; set; }

    [Column("outbound_mbps")]
    public ulong? OutboundMbps { get; set; }

    [Column("total_bytes_per_second")]
    public ulong? TotalBytesPerSecond { get; set; }

    [Column("total_iops")]
    public ulong? TotalIops { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_floating_ips")]
[PrimaryKey(nameof(Id))]
public sealed class FloatingIpRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("address", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Address { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string State { get; set; } = "available";

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string? VmUuid { get; set; }

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string? VmName { get; set; }

    [Column("notes", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string Notes { get; set; } = string.Empty;

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_vm_firewall_rules")]
[PrimaryKey(nameof(Id))]
public sealed class VmFirewallRuleRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("direction", TypeName = "varchar(8)")]
    [MaxLength(8)]
    public string Direction { get; set; } = "in";

    [Column("protocol", TypeName = "varchar(8)")]
    [MaxLength(8)]
    public string Protocol { get; set; } = "tcp";

    [Column("port_range", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string PortRange { get; set; } = string.Empty;

    [Column("cidr", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Cidr { get; set; } = string.Empty;

    [Column("action", TypeName = "varchar(8)")]
    [MaxLength(8)]
    public string Action { get; set; } = "accept";

    [Column("priority", TypeName = "int")]
    public int Priority { get; set; } = 100;

    [Column("enabled")]
    public bool Enabled { get; set; } = true;

    [Column("notes", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string Notes { get; set; } = string.Empty;

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_ha_policies")]
[PrimaryKey(nameof(Id))]
public sealed class HaPolicyRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("enabled")]
    public bool Enabled { get; set; }

    [Column("priority", TypeName = "int")]
    public int Priority { get; set; } = 100;

    [Column("max_restarts", TypeName = "int")]
    public int MaxRestarts { get; set; } = 3;

    [Column("require_quorum")]
    public bool RequireQuorum { get; set; } = true;

    [Column("state", TypeName = "varchar(24)")]
    [MaxLength(24)]
    public string State { get; set; } = "idle";

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_replication_jobs")]
[PrimaryKey(nameof(Id))]
public sealed class ReplicationJobRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("vm_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string VmName { get; set; } = string.Empty;

    [Column("target_node", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string TargetNode { get; set; } = string.Empty;

    [Column("interval_hours", TypeName = "int")]
    public int IntervalHours { get; set; } = 24;

    [Column("enabled")]
    public bool Enabled { get; set; } = true;

    [Column("last_status", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string? LastStatus { get; set; }

    [Column("next_run_at", TypeName = "datetime(6)")]
    public DateTime NextRunAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

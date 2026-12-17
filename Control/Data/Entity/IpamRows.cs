using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_ipam_lock")]
[PrimaryKey(nameof(Id))]
public sealed class IpamLockRow
{
    [Column("id", TypeName = "int")]
    public int Id { get; set; }
}

[Table("kvm_ipam_pools")]
[PrimaryKey(nameof(Id))]
public sealed class IpamPoolRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Column("cidr", TypeName = "varchar(18)")]
    [MaxLength(18)]
    public string Cidr { get; set; } = string.Empty;

    [Column("first_address", TypeName = "bigint")]
    public long FirstAddress { get; set; }

    [Column("last_address", TypeName = "bigint")]
    public long LastAddress { get; set; }

    [Column("gateway", TypeName = "varchar(15)")]
    [MaxLength(15)]
    public string? Gateway { get; set; }

    [Column("dns_json", TypeName = "text")]
    public string DnsJson { get; set; } = string.Empty;

    [Column("search_json", TypeName = "text")]
    public string SearchJson { get; set; } = string.Empty;

    [Column("enabled", TypeName = "tinyint(1)")]
    public bool Enabled { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_ipam_pool_nodes")]
[PrimaryKey(nameof(PoolId), nameof(NodeId), nameof(Bridge))]
public sealed class IpamPoolNodeRow
{
    [Column("pool_id", TypeName = "char")]
    [MaxLength(32)]
    public string PoolId { get; set; } = string.Empty;

    [Column("node_id", TypeName = "char")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("bridge", TypeName = "varchar(15)")]
    [MaxLength(15)]
    public string Bridge { get; set; } = string.Empty;
}

[Table("kvm_ipam_addresses")]
[PrimaryKey(nameof(Id))]
public sealed class IpamAddressRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("pool_id", TypeName = "char")]
    [MaxLength(32)]
    public string PoolId { get; set; } = string.Empty;

    [Column("address_value", TypeName = "bigint")]
    public long AddressValue { get; set; }

    [Column("address", TypeName = "varchar(15)")]
    [MaxLength(15)]
    public string Address { get; set; } = string.Empty;

    [Column("binding_id", TypeName = "char")]
    [MaxLength(32)]
    public string? BindingId { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }
}

[Table("kvm_creation_intents")]
[PrimaryKey(nameof(Id))]
public sealed class CreationIntentRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("creation_id", TypeName = "char")]
    [MaxLength(32)]
    public string CreationId { get; set; } = string.Empty;

    [Column("planned_uuid", TypeName = "char")]
    [MaxLength(36)]
    public string PlannedUuid { get; set; } = string.Empty;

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

    [Column("actor_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string ActorId { get; set; } = string.Empty;

    [Column("actor_name", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string ActorName { get; set; } = string.Empty;

    [Column("action", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Action { get; set; } = string.Empty;

    [Column("idempotency_key", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string IdempotencyKey { get; set; } = string.Empty;

    [Column("fingerprint", TypeName = "char")]
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    [Column("image_version_id", TypeName = "char")]
    [MaxLength(32)]
    public string ImageVersionId { get; set; } = string.Empty;

    [Column("image_hash", TypeName = "char")]
    [MaxLength(64)]
    public string ImageHash { get; set; } = string.Empty;

    [Column("mac", TypeName = "varchar(17)")]
    [MaxLength(17)]
    public string Mac { get; set; } = string.Empty;

    [Column("binding_id", TypeName = "char")]
    [MaxLength(32)]
    public string? BindingId { get; set; }

    [Column("network_json", TypeName = "text")]
    public string? NetworkJson { get; set; }

    [Column("request_cipher", TypeName = "longtext")]
    public string RequestCipher { get; set; } = string.Empty;

    [Column("unmanaged_address", TypeName = "varchar(15)")]
    [MaxLength(15)]
    public string? UnmanagedAddress { get; set; }

    [Column("unmanaged_address_value", TypeName = "bigint")]
    public long? UnmanagedAddressValue { get; set; }

    [Column("state", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string State { get; set; } = string.Empty;

    [Column("operation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string? OperationId { get; set; }

    [Column("correlation_id", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string CorrelationId { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_ipam_bindings")]
[PrimaryKey(nameof(Id))]
public sealed class IpamBindingRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("intent_id", TypeName = "char")]
    [MaxLength(32)]
    public string IntentId { get; set; } = string.Empty;

    [Column("pool_id", TypeName = "char")]
    [MaxLength(32)]
    public string PoolId { get; set; } = string.Empty;

    [Column("address_id", TypeName = "char")]
    [MaxLength(32)]
    public string AddressId { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(20)")]
    [MaxLength(20)]
    public string State { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

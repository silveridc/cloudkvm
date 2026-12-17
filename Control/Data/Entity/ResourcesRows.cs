using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_resource_lock")]
[PrimaryKey(nameof(Id))]
public sealed class ResourceLockRow
{
    [Column("id", TypeName = "int")]
    public int Id { get; set; }
}

[Table("kvm_resource_settings")]
[PrimaryKey(nameof(SettingKey))]
public sealed class ResourceSettingRow
{
    [Column("setting_key", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string SettingKey { get; set; } = string.Empty;

    [Column("setting_value", TypeName = "text")]
    public string SettingValue { get; set; } = string.Empty;
}

[Table("kvm_regions")]
[PrimaryKey(nameof(Id))]
public sealed class RegionRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Column("normalized_name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string NormalizedName { get; set; } = string.Empty;

    [Column("description", TypeName = "varchar(1000)")]
    [MaxLength(1000)]
    public string Description { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_node_groups")]
[PrimaryKey(nameof(Id))]
public sealed class NodeGroupRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("region_id", TypeName = "char")]
    [MaxLength(32)]
    public string? RegionId { get; set; }

    [Column("name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Column("normalized_name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string NormalizedName { get; set; } = string.Empty;

    [Column("description", TypeName = "varchar(1000)")]
    [MaxLength(1000)]
    public string Description { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_nodes")]
[PrimaryKey(nameof(Id))]
public sealed class NodeRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string Name { get; set; } = string.Empty;

    [Column("display_name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string DisplayName { get; set; } = string.Empty;

    [Column("address", TypeName = "varchar(2048)")]
    [MaxLength(2048)]
    public string Address { get; set; } = string.Empty;

    [Column("region_id", TypeName = "char")]
    [MaxLength(32)]
    public string? RegionId { get; set; }

    [Column("group_id", TypeName = "char")]
    [MaxLength(32)]
    public string? GroupId { get; set; }

    [Column("enabled", TypeName = "tinyint(1)")]
    public bool Enabled { get; set; }

    [Column("maintenance", TypeName = "tinyint(1)")]
    public bool Maintenance { get; set; }

    [Column("allow_self_signed", TypeName = "tinyint(1)")]
    public bool AllowSelfSigned { get; set; }

    [Column("rpc_token_cipher", TypeName = "text")]
    public string RpcTokenCipher { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }

    [Column("last_check_at", TypeName = "datetime(6)")]
    public DateTime? LastCheckAt { get; set; }

    [Column("last_check_json", TypeName = "longtext")]
    public string? LastCheckJson { get; set; }
}

[Table("kvm_image_catalog")]
[PrimaryKey(nameof(Id))]
public sealed class ImageCatalogRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Column("file_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string FileName { get; set; } = string.Empty;

    [Column("os_family", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string OsFamily { get; set; } = string.Empty;

    [Column("architecture", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Architecture { get; set; } = string.Empty;

    [Column("description", TypeName = "varchar(1000)")]
    [MaxLength(1000)]
    public string Description { get; set; } = string.Empty;

    [Column("enabled", TypeName = "tinyint(1)")]
    public bool Enabled { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_vm_metadata")]
[PrimaryKey(nameof(NodeId), nameof(VmUuid))]
public sealed class VmMetadataRow
{
    [Column("node_id", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("vm_uuid", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string VmUuid { get; set; } = string.Empty;

    [Column("display_name", TypeName = "varchar(100)")]
    [MaxLength(100)]
    public string DisplayName { get; set; } = string.Empty;

    [Column("notes", TypeName = "varchar(1000)")]
    [MaxLength(1000)]
    public string Notes { get; set; } = string.Empty;

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

[Table("kvm_node_agents")]
[PrimaryKey(nameof(NodeId))]
public sealed class NodeAgentRow
{
    [Column("node_id", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string NodeId { get; set; } = string.Empty;

    [Column("agent_id", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string AgentId { get; set; } = string.Empty;
}

using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Control.Data.Entity;

[Table("kvm_alert_rules")]
[PrimaryKey(nameof(Id))]
public sealed class AlertRuleRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    [Column("metric", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Metric { get; set; } = "cpu";

    [Column("threshold")]
    public double Threshold { get; set; }

    [Column("node_filter", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string NodeFilter { get; set; } = string.Empty;

    [Column("webhook_url", TypeName = "varchar(256)")]
    [MaxLength(256)]
    public string WebhookUrl { get; set; } = string.Empty;

    [Column("enabled")]
    public bool Enabled { get; set; } = true;

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }
}

[Table("kvm_alert_events")]
[PrimaryKey(nameof(Id))]
public sealed class AlertEventRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("rule_id", TypeName = "char")]
    [MaxLength(32)]
    public string RuleId { get; set; } = string.Empty;

    [Column("rule_name", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string RuleName { get; set; } = string.Empty;

    [Column("node_name", TypeName = "varchar(63)")]
    [MaxLength(63)]
    public string NodeName { get; set; } = string.Empty;

    [Column("metric", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string Metric { get; set; } = string.Empty;

    [Column("observed_value")]
    public double ObservedValue { get; set; }

    [Column("threshold")]
    public double Threshold { get; set; }

    [Column("state", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string State { get; set; } = "firing";

    [Column("triggered_at", TypeName = "datetime(6)")]
    public DateTime TriggeredAt { get; set; }

    [Column("resolved_at", TypeName = "datetime(6)")]
    public DateTime? ResolvedAt { get; set; }
}

[Table("kvm_api_tokens")]
[PrimaryKey(nameof(Id))]
public sealed class ApiTokenRow
{
    [Column("id", TypeName = "char")]
    [MaxLength(32)]
    public string Id { get; set; } = string.Empty;

    [Column("owner_user_id", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string OwnerUserId { get; set; } = string.Empty;

    [Column("owner_user_name", TypeName = "varchar(128)")]
    [MaxLength(128)]
    public string OwnerUserName { get; set; } = string.Empty;

    [Column("name", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    [Column("token_prefix", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string TokenPrefix { get; set; } = string.Empty;

    [Column("token_hash", TypeName = "char")]
    [MaxLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    [Column("permissions_json", TypeName = "text")]
    public string PermissionsJson { get; set; } = "[]";

    [Column("expires_at", TypeName = "datetime(6)")]
    public DateTime ExpiresAt { get; set; }

    [Column("last_used_at", TypeName = "datetime(6)")]
    public DateTime? LastUsedAt { get; set; }

    [Column("revoked")]
    public bool Revoked { get; set; }

    [Column("created_at", TypeName = "datetime(6)")]
    public DateTime CreatedAt { get; set; }
}

[Table("kvm_user_totp")]
[PrimaryKey(nameof(UserId))]
public sealed class UserTotpRow
{
    [Column("user_id", TypeName = "varchar(64)")]
    [MaxLength(64)]
    public string UserId { get; set; } = string.Empty;

    [Column("protected_secret", TypeName = "text")]
    public string ProtectedSecret { get; set; } = string.Empty;

    [Column("enabled")]
    public bool Enabled { get; set; }

    [Column("recovery_hashes_json", TypeName = "text")]
    public string RecoveryHashesJson { get; set; } = "[]";

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }
}

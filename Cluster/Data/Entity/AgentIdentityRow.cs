using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Cluster.Data.Entity;

[Table("kvm_cluster_agent_identity")]
[PrimaryKey(nameof(Id))]
public sealed class AgentIdentityRow
{
    [Column("id", TypeName = "tinyint")]
    public sbyte Id { get; set; }

    [Column("agent_id", TypeName = "varchar(36)")]
    [MaxLength(36)]
    public string AgentId { get; set; } = string.Empty;
}

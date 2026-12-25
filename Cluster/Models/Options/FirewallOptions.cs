namespace Cluster.Models.Options;

public sealed class FirewallOptions
{
    public const string SectionName = "Firewall";

    public bool Enabled { get; init; }

    public string StateDirectory { get; init; } = "/var/lib/kvmcontrol/firewall";

    public string TableName { get; init; } = "kvmcontrol_fw";
}

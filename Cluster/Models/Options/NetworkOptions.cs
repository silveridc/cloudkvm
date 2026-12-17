namespace Cluster.Models.Options;

public sealed class NetworkOptions
{
    public const string SectionName = "Network";

    // Empty denies all bridge mutations.
    public string[] AllowedBridgePrefixes { get; init; } = ["kvmbr"];

    // Empty prevents attaching any host ports.
    public string[] AllowedPorts { get; init; } = [];

    // IPv4 CIDRs; empty denies all NAT listen addresses.
    public string[] AllowedNatListenCidrs { get; init; } = [];

    // IPv4 CIDRs also used to generate forward-chain isolation rules.
    public string[] AllowedNatTargetCidrs { get; init; } = [];

    // Clamped to 0-256.
    public int MaximumBridgePorts { get; init; } = 32;
}

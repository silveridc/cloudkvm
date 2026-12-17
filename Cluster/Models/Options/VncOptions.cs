namespace Cluster.Models.Options;

public sealed class VncOptions
{
    public const string SectionName = "Vnc";

    public int SessionLifetimeSeconds { get; init; } = 300;

    public int MaximumSessions { get; init; } = 32;
}

namespace Cluster.Models.Options;

public sealed class VncOptions
{
    public const string SectionName = "Vnc";

    public int SessionLifetimeSeconds { get; init; } = 300;

    public int MaximumSessions { get; init; } = 32;

    public string WebsockifyPath { get; init; } = "/usr/bin/websockify";

    // Bound only on IPv4 loopback, independently of the public HTTPS listener.
    public int WebsockifyPort { get; init; } = 6081;

    // Zero lets the private IPv4 loopback callback use an available port.
    public int WebsockifyCallbackPort { get; init; } = 0;
}

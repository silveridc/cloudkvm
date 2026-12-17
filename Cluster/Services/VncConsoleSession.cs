namespace Cluster.Services;

public sealed class VncConsoleSession(
    string id,
    string virtualMachineName,
    DateTimeOffset expiresAt,
    int vncPort)
{
    // Lowercase hex from 32 random bytes.
    public string Id { get; } = id;

    // Only one session per guest may exist at a time.
    public string VirtualMachineName { get; } = virtualMachineName;

    // UTC deadline; proxy connections are actively closed on expiry.
    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    // Host loopback port, calculated as 5900 plus the VNC display number.
    public int VncPort { get; } = vncPort;
}

using Cluster.Services;

namespace Cluster.Interface;

public interface IVncConsoleService
{
    // Returns a single-use session and temporary password for a running managed guest.
    Task<VncConsoleOpenResult> OpenAsync(string name, CancellationToken cancellationToken);

    // Authenticates before claiming a session, then forwards WebSocket traffic until its deadline.
    Task ProxyAsync(HttpContext context);

    // Removes expired, unconnected sessions and invalidates their passwords.
    Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken);
}

using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster.Interface;

public interface IVncConsoleService
{
    // Returns a single-use session and temporary password for a running managed guest.
    Task<VncConsoleOpenResult> OpenAsync(string name, CancellationToken cancellationToken);

    // The first frame contains only the session ID; subsequent frames carry VNC bytes.
    // Consumes the session once and forwards until disconnection, cancellation or expiry.
    Task ProxyAsync(IAsyncStreamReader<VncProxyFrame> requestStream, IServerStreamWriter<VncProxyFrame> responseStream, CancellationToken cancellationToken);

    // Removes expired, unconnected sessions and invalidates their passwords.
    Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken);
}

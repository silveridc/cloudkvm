using Grpc.Net.Client;
using Kvm.Protos;

namespace Control.Services;

public sealed class CachedClusterClient(
    string fingerprint,
    GrpcChannel channel,
    SocketsHttpHandler httpHandler,
    ClusterAgent.ClusterAgentClient client) : IDisposable
{
    public string Fingerprint { get; } = fingerprint;

    public ClusterAgent.ClusterAgentClient Client { get; } = client;

    public void Dispose()
    {
        channel.Dispose();
        httpHandler.Dispose();
    }
}

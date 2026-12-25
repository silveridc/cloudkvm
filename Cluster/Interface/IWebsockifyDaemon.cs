using Cluster.Services;

namespace Cluster.Interface;

public interface IWebsockifyDaemon
{
    Task<WebsockifyEndpoint> GetEndpointAsync(CancellationToken cancellationToken);
}

namespace Cluster.Interface;

public interface IWebsockifyProcessRunner
{
    Task<IWebsockifyProcess> StartAsync(
        string executable,
        int port,
        string tokenSource,
        CancellationToken stoppingToken,
        CancellationToken cancellationToken);
}

public interface IWebsockifyProcess : IAsyncDisposable
{
    int Port { get; }

    // Cancels when this daemon generation exits; active gateways must disconnect.
    CancellationToken Exited { get; }
}

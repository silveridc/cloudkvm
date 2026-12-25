namespace Cluster.Services;

public sealed record WebsockifyEndpoint(int Port, CancellationToken Exited);

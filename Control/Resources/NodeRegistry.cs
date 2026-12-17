using System.Collections.Frozen;

namespace Control.Resources;

// Request paths read an immutable snapshot; no synchronous database waits occur during RPC resolution.
public sealed class NodeRegistry(ResourceStore store, ILogger<NodeRegistry> logger) : BackgroundService, INodeRegistry
{
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private FrozenDictionary<string, NodeConnection> _nodes = FrozenDictionary<string, NodeConnection>.Empty;

    public IReadOnlyList<NodeConnection> GetNodes()
    {
        return Volatile.Read(ref _nodes).Values.OrderBy(node => node.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public bool TryGetNode(string name, out NodeConnection? connection)
    {
        return Volatile.Read(ref _nodes).TryGetValue(name, out connection);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            IReadOnlyList<NodeConnection> nodes = await store.ConnectionsAsync(cancellationToken);
            Volatile.Write(ref _nodes, nodes.ToFrozenDictionary(node => node.Name, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RefreshAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Unable to refresh the node directory; the last loaded snapshot remains active.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

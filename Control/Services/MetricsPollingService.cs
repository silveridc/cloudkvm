using Control.Interface;
using Control.Resources;
using Grpc.Core;
using Kvm.Protos;
using System.Collections.Concurrent;

namespace Control.Services;

// Polls configured nodes with bounded concurrency; request-path aggregates read MetricsStore only.
public sealed class MetricsPollingService(
    IClusterClientFactory clusterClientFactory,
    INodeRegistry nodeRegistry,
    IOptionsMonitor<ClusterMetricsOptions> metricsOptions,
    MetricsStore metricsStore,
    MetricsHistoryStore history,
    ILogger<MetricsPollingService> logger) : BackgroundService
{
    private const int _callTimeoutSeconds = 10;

    private const string _unimplementedError = "The cluster agent does not implement metrics collection; upgrade the cluster agent.";

    // Warn once per failure streak, then use Debug until recovery.
    private readonly ConcurrentDictionary<string, bool> _failingNodes = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(Math.Max(1, metricsOptions.CurrentValue.PollIntervalSeconds)));
        DateTimeOffset nextCleanup = DateTimeOffset.MinValue;
        while (true)
        {
            await PollAllNodesAsync(stoppingToken);
            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (now >= nextCleanup)
                {
                    nextCleanup = await CleanupAsync(now, stoppingToken);
                }

                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<DateTimeOffset> CleanupAsync(DateTimeOffset now, CancellationToken stoppingToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            bool more = await history.PruneAsync(now, timeout.Token);
            return more ? now : now.AddMinutes(1);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Unable to prune expired virtual machine metrics.");
            return now.AddMinutes(1);
        }
    }

    private async Task PollAllNodesAsync(CancellationToken stoppingToken)
    {
        IReadOnlyList<NodeConnection> nodes = nodeRegistry.GetNodes();
        if (nodes.Count == 0)
        {
            return;
        }

        ClusterMetricsOptions options = metricsOptions.CurrentValue;
        int concurrency = Math.Clamp(options.MaxConcurrentPolls, 1, nodes.Count);
        using SemaphoreSlim gate = new(concurrency, concurrency);
        try
        {
            await Task.WhenAll(nodes.Select(async connection =>
            {
                try
                {
                    await PollNodeAsync(connection, gate, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                }
            }));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task PollNodeAsync(NodeConnection connection, SemaphoreSlim gate, CancellationToken stoppingToken)
    {
        string node = connection.Name;
        await gate.WaitAsync(stoppingToken);
        try
        {
            if (connection.Id is not string nodeId || !clusterClientFactory.TryCreate(node, nodeId, connection.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
            {
                RecordFailure(node, "The node address or RPC token is not configured.");
                return;
            }

            NodeMetricsReply reply;
            try
            {
                reply = await client.GetNodeMetricsAsync(
                    new NodeMetricsRequest(),
                    deadline: DateTime.UtcNow.AddSeconds(_callTimeoutSeconds),
                    cancellationToken: stoppingToken);
            }
            catch (RpcException exception) when (exception.StatusCode == StatusCode.Unimplemented)
            {
                // Older agents lack this RPC; retain the last-good sample and warn only once.
                metricsStore.RecordFailure(node, _unimplementedError);
                if (_failingNodes.TryAdd(node, true))
                {
                    logger.LogWarning("The cluster agent for node {Node} does not implement metrics collection; node metrics stay disabled until the agent is upgraded.", node);
                }

                return;
            }
            catch (RpcException exception)
            {
                RecordFailure(node, exception.Status.Detail is { Length: > 0 } detail ? detail : exception.StatusCode.ToString());
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                RecordFailure(node, exception.Message);
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            NodeMetricsEntry entry = metricsStore.RecordSuccess(node, reply, now, nodeId, connection.AgentId);
            if (_failingNodes.TryRemove(node, out _))
            {
                logger.LogInformation("Node {Node} responded to metrics collection again.", node);
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await history.RecordAsync(entry, timeout.Token);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Unable to persist virtual machine metrics for node {Node}.", node);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void RecordFailure(string node, string error)
    {
        metricsStore.RecordFailure(node, error);
        if (_failingNodes.TryAdd(node, true))
        {
            logger.LogWarning("Unable to collect metrics from node {Node}: {Error}", node, error);
        }
        else
        {
            logger.LogDebug("Unable to collect metrics from node {Node}: {Error}", node, error);
        }
    }
}

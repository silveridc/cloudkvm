using Control.Services;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Kvm.Protos;
using System.Diagnostics;

namespace Control.Resources;

public sealed class NodeConnectionCheck
{
    public async Task<NodeCheckResult> CheckAsync(NodeConnection connection, CancellationToken cancellationToken)
    {
        DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(connection.RpcToken))
        {
            return new(checkedAt, false, "unconfigured", "RPC token is not configured.", null, null, null, false);
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        using SocketsHttpHandler handler = ClusterClientFactory.CreateHttpHandler(connection.AllowSelfSignedCertificate);
        using GrpcChannel channel = GrpcChannel.ForAddress(connection.Address, new GrpcChannelOptions { HttpHandler = new RpcPathHandler(handler) });
        ClusterAgent.ClusterAgentClient client = new(channel.Intercept(new ClusterAuthenticationInterceptor(connection.RpcToken)));
        NodeInventoryReply? inventory = null;
        HostStatusReply? host = null;
        StatusCode? inventoryError = null;
        StatusCode? hostError = null;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        Task inventoryTask = ReadInventoryAsync();
        Task hostTask = ReadHostAsync();
        await Task.WhenAll(inventoryTask, hostTask);
        bool reachable = inventory is not null || host is not null;
        string status = host is not null ? "ready" : reachable ? "degraded" : "unreachable";
        string message = host is not null
            ? inventory is null ? "Host connection succeeded; node inventory is unavailable. Check the agent version." : "Host and node inventory connections succeeded."
            : reachable ? "Agent is reachable; libvirt status check failed." : ErrorMessage(inventoryError ?? hostError);
        return new(checkedAt, reachable, status, message, elapsed.ElapsedMilliseconds, inventory?.HostName ?? host?.HostName, inventory?.AgentVersion, inventory is not null);

        async Task ReadInventoryAsync()
        {
            try
            {
                inventory = await client.GetNodeInventoryAsync(new NodeInventoryRequest(), deadline: deadline, cancellationToken: cancellationToken);
            }
            catch (RpcException exception) when (!cancellationToken.IsCancellationRequested)
            {
                inventoryError = exception.StatusCode;
            }
        }

        async Task ReadHostAsync()
        {
            try
            {
                host = await client.GetHostStatusAsync(new HostStatusRequest(), deadline: deadline, cancellationToken: cancellationToken);
            }
            catch (RpcException exception) when (!cancellationToken.IsCancellationRequested)
            {
                hostError = exception.StatusCode;
            }
        }
    }

    private static string ErrorMessage(StatusCode? code)
    {
        return code switch
        {
            StatusCode.Unauthenticated or StatusCode.PermissionDenied => "Node rejected authentication. Check the RPC token.",
            StatusCode.DeadlineExceeded => "Node check timed out. Check the address and network.",
            _ => "Unable to connect to the node. Check the agent, HTTPS certificate, and network.",
        };
    }
}

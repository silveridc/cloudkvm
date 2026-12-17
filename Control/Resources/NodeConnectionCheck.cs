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
            return new(checkedAt, false, "unconfigured", "尚未配置 RPC 令牌。", null, null, null, false);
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
            ? inventory is null ? "宿主连接正常；节点清单不可用，请检查代理版本。" : "宿主与节点清单连接正常。"
            : reachable ? "代理可达；libvirt 状态检查未成功。" : ErrorMessage(inventoryError ?? hostError);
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
            StatusCode.Unauthenticated or StatusCode.PermissionDenied => "节点拒绝认证，请检查 RPC 令牌。",
            StatusCode.DeadlineExceeded => "节点检查超时，请检查地址与网络。",
            _ => "无法连接节点，请检查代理、HTTPS 证书和网络。",
        };
    }
}

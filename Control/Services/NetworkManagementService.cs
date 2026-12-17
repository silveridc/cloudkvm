using Control.Interface;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using HttpCreateBridgeRequest = Control.Model.Requests.CreateBridgeRequest;
using HttpCreateNatRuleRequest = Control.Model.Requests.CreateNatRuleRequest;

namespace Control.Services;

public sealed class NetworkManagementService(IClusterClientFactory clusterClientFactory, OperationSubmissionService submissions)
{
    public async Task<AdminServiceResult<IReadOnlyList<BridgeResponse>>> ListBridgesAsync(string node, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<BridgeResponse>>.NotFound();
        }

        try
        {
            ListNetworksReply reply = await client.ListNetworksAsync(new ListNetworksRequest(), cancellationToken: cancellationToken);
            return AdminServiceResult<IReadOnlyList<BridgeResponse>>.Ok(reply.Networks.Select(ToResponse).ToArray());
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<IReadOnlyList<BridgeResponse>>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateBridgeAsync(
        string node,
        HttpCreateBridgeRequest request,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryGetBridgeType(request.Type, out BridgeType type))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("type", Resources.Localization.API.invalid_bridge_type);
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        return await submissions.EnqueueAsync(
            "network.bridge.create",
            node,
            request,
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            request.Name,
            async token =>
            {
                NetworkReply reply = await client.CreateBridgeAsync(
                    new Kvm.Protos.CreateBridgeRequest
                    {
                        Name = request.Name,
                        Type = type,
                        Ports = { request.Ports ?? [] },
                    },
                    cancellationToken: token);
                return ToResponse(reply.Network);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DeleteBridgeAsync(
        string node,
        string name,
        string type,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryGetBridgeType(type, out BridgeType bridgeType))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("type", Resources.Localization.API.invalid_bridge_type);
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        return await submissions.EnqueueAsync(
            "network.bridge.delete",
            node,
            new DeleteBridgeOperationPayload(name, type),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                await client.DeleteBridgeAsync(new DeleteBridgeRequest { Name = name, Type = bridgeType }, cancellationToken: token);
                return null;
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<IReadOnlyList<NatRuleResponse>>> ListNatRulesAsync(string node, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<NatRuleResponse>>.NotFound();
        }

        try
        {
            ListNatRulesReply reply = await client.ListNatRulesAsync(new ListNatRulesRequest(), cancellationToken: cancellationToken);
            return AdminServiceResult<IReadOnlyList<NatRuleResponse>>.Ok(reply.Rules.Select(ToResponse).ToArray());
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<IReadOnlyList<NatRuleResponse>>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateNatRuleAsync(
        string node,
        HttpCreateNatRuleRequest request,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        return await submissions.EnqueueAsync(
            "network.nat.create",
            node,
            request,
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            string.Empty,
            async token =>
            {
                NatRuleReply reply = await client.CreateNatRuleAsync(
                    new Kvm.Protos.CreateNatRuleRequest
                    {
                        Protocol = request.Protocol,
                        ListenAddress = request.ListenAddress,
                        ListenPort = request.ListenPort,
                        TargetAddress = request.TargetAddress,
                        TargetPort = request.TargetPort,
                    },
                    cancellationToken: token);
                return ToResponse(reply.Rule);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DeleteNatRuleAsync(
        string node,
        string id,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        return await submissions.EnqueueAsync(
            "network.nat.delete",
            node,
            new DeleteNatRuleOperationPayload(id),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            id,
            async token =>
            {
                await client.DeleteNatRuleAsync(new DeleteNatRuleRequest { Id = id }, cancellationToken: token);
                return null;
            },
            cancellationToken);
    }

    private static bool TryGetBridgeType(string type, out BridgeType bridgeType)
    {
        bridgeType = type.ToLowerInvariant() switch
        {
            "linux" => BridgeType.Linux,
            "open-vswitch" => BridgeType.OpenVswitch,
            _ => BridgeType.Unspecified,
        };
        return bridgeType != BridgeType.Unspecified;
    }

    private static BridgeResponse ToResponse(Network source)
    {
        return new(source.Name, source.Type == BridgeType.Linux ? "linux" : "open-vswitch", source.Ports, source.Up);
    }

    private static NatRuleResponse ToResponse(NatRule source)
    {
        return new(source.Id, source.Protocol, source.ListenAddress, source.ListenPort, source.TargetAddress, source.TargetPort);
    }

    private sealed record DeleteBridgeOperationPayload(string Name, string Type);

    private sealed record DeleteNatRuleOperationPayload(string Id);
}

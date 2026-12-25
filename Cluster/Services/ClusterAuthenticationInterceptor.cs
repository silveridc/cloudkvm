using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Cluster.Services;

// Compares hashed Bearer tokens from the authorization metadata in constant time.
public sealed class ClusterAuthenticationInterceptor(IOptions<Models.Options.RpcOptions> options) : Interceptor
{
    private const string _tokenHeader = "authorization";

    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
        where TRequest : class
        where TResponse : class
    {
        Validate(context);
        return continuation(request, context);
    }

    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        DuplexStreamingServerMethod<TRequest, TResponse> continuation)
        where TRequest : class
        where TResponse : class
    {
        Validate(context);
        return continuation(requestStream, responseStream, context);
    }

    private void Validate(ServerCallContext context)
    {
        string token = options.Value.Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Cluster RPC token is not configured."));
        }

        Metadata.Entry[] entries = context.RequestHeaders
            .Where(entry => !entry.IsBinary && entry.Key.Equals(_tokenHeader, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (entries.Length != 1)
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Cluster RPC authentication failed."));
        }

        if (!ClusterRpcAuthentication.IsAuthorized(token, entries[0].Value))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Cluster RPC authentication failed."));
        }
    }
}

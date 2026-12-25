using System.Net;
using Yarp.ReverseProxy.Forwarder;

namespace Cluster.Services;

internal sealed class VncConsoleTransformer(string sessionId) : HttpTransformer
{
    public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
        foreach (string name in proxyRequest.Headers.Select(header => header.Key).ToArray())
        {
            if (!IsHandshakeHeader(name))
            {
                proxyRequest.Headers.Remove(name);
            }
        }

        proxyRequest.Content?.Headers.Clear();
        proxyRequest.Headers.Host = sessionId;
        proxyRequest.RequestUri = new Uri("http://localhost/");
        proxyRequest.Version = HttpVersion.Version11;
        proxyRequest.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
    }

    public override async ValueTask<bool> TransformResponseAsync(HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
    {
        if (proxyResponse?.StatusCode != HttpStatusCode.SwitchingProtocols)
        {
            httpContext.Response.StatusCode = StatusCodes.Status502BadGateway;
            return false;
        }

        bool result = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
        foreach (string name in httpContext.Response.Headers.Keys.ToArray())
        {
            if (!IsHandshakeHeader(name) && !name.Equals("Sec-WebSocket-Accept", StringComparison.OrdinalIgnoreCase))
            {
                httpContext.Response.Headers.Remove(name);
            }
        }

        return result;
    }

    private static bool IsHandshakeHeader(string name)
    {
        return name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sec-WebSocket-Version", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase);
    }
}

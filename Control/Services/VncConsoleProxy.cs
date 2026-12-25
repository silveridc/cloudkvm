using Control.Model;
using Control.Resources;
using System.Net;
using System.Net.Http;
using Yarp.ReverseProxy.Forwarder;

namespace Control.Services;

public sealed class VncConsoleProxy(
    INodeRegistry registry,
    VncConsoleTicketStore ticketStore,
    IHttpForwarder forwarder,
    ILogger<VncConsoleProxy> logger)
{
    private const string _ticketCookieName = "kvm-console-ticket";
    private static readonly ForwarderRequestConfig _forwarderConfig = new()
    {
        Version = HttpVersion.Version11,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        ActivityTimeout = TimeSpan.FromHours(1),
    };

    public static void WriteTicketCookie(HttpResponse response, VncTicketCreation ticket)
    {
        response.Cookies.Append(_ticketCookieName, ticket.Token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Expires = ticket.ExpiresAt,
            Path = "/api/v1/consoles",
        });
    }

    public async Task ProxyAsync(HttpContext context)
    {
        try
        {
            await ForwardAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning("VNC WebSocket forwarding failed ({Category}).", exception.GetType().Name);
            SetBadGateway(context);
        }
    }

    private async Task ForwardAsync(HttpContext context)
    {
        if (!context.Request.IsHttps
            || (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsConnect(context.Request.Method))
            || context.Request.QueryString.HasValue
            || context.Request.ContentLength is > 0 || context.Request.Headers.TransferEncoding.Count > 0
            || !context.WebSockets.IsWebSocketRequest || !IsSameOrigin(context)
            || !context.Request.Cookies.TryGetValue(_ticketCookieName, out string? ticketToken))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        VncConsoleTicket? ticket = await ticketStore.TakeAsync(ticketToken, context.RequestAborted);
        context.Response.Cookies.Delete("kvm-console-ticket", new CookieOptions { Path = "/api/v1/consoles" });
        if (ticket is null || !registry.TryGetNode(ticket.Node, out NodeConnection? connection) || connection is null
            || connection.Maintenance
            || string.IsNullOrWhiteSpace(connection.RpcToken))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using SocketsHttpHandler handler = ClusterClientFactory.CreateHttpHandler(connection.AllowSelfSignedCertificate);
        handler.UseProxy = false;
        handler.UseCookies = false;
        handler.AllowAutoRedirect = false;
        handler.AutomaticDecompression = DecompressionMethods.None;
        handler.ActivityHeadersPropagator = null;
        handler.ConnectTimeout = TimeSpan.FromSeconds(10);
        using HttpMessageInvoker client = new(handler, disposeHandler: false);
        ForwarderError error = await forwarder.SendAsync(
                context,
                connection.Address.TrimEnd('/') + "/",
                client,
                _forwarderConfig,
                new ClusterVncTransformer(ticket.ClusterSessionId, connection.RpcToken),
                context.RequestAborted);
        if (error != ForwarderError.None && !context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("VNC WebSocket forwarding failed ({Category}).", error);
            SetBadGateway(context);
        }
    }

    private static bool IsSameOrigin(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin;
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        return Uri.TryCreate(origin, UriKind.Absolute, out Uri? originUri)
            && string.Equals(originUri.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(originUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static void SetBadGateway(HttpContext context)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
        else
        {
            context.Abort();
        }
    }

    private sealed class ClusterVncTransformer(string sessionId, string rpcToken) : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(
            HttpContext context,
            HttpRequestMessage proxyRequest,
            string destinationPrefix,
            CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(context, proxyRequest, destinationPrefix, cancellationToken);
            proxyRequest.RequestUri = new Uri(destinationPrefix.TrimEnd('/') + "/consoles");
            proxyRequest.Content?.Headers.Clear();
            foreach (string headerName in proxyRequest.Headers.Select(header => header.Key).ToArray())
            {
                if (!IsWebSocketHandshakeHeader(headerName))
                {
                    proxyRequest.Headers.Remove(headerName);
                }
            }

            proxyRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {rpcToken}");
            proxyRequest.Headers.TryAddWithoutValidation("x-kvm-console-session", sessionId);
            proxyRequest.Headers.Host = null;
        }

        private static bool IsWebSocketHandshakeHeader(string name)
        {
            return name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Sec-WebSocket-Version", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase);
        }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            if (proxyResponse?.StatusCode != HttpStatusCode.SwitchingProtocols)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                return false;
            }

            foreach (string headerName in proxyResponse.Headers.Select(header => header.Key).ToArray())
            {
                if (!IsWebSocketHandshakeHeader(headerName) && !headerName.Equals("Sec-WebSocket-Accept", StringComparison.OrdinalIgnoreCase))
                {
                    proxyResponse.Headers.Remove(headerName);
                }
            }

            return await base.TransformResponseAsync(context, proxyResponse, cancellationToken);
        }
    }
}

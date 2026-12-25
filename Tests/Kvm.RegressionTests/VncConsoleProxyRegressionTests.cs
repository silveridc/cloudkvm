using Control.Model;
using Control.Model.Options;
using Control.Resources;
using Control.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yarp.ReverseProxy.Forwarder;

public static class VncConsoleProxyRegressionTests
{
    private const string _rpcToken = "node-rpc-secret-marker";
    private const string _password = "vnc-password-secret-marker";
    private const string _clientSecret = "browser-secret-marker";
    private static readonly string _sessionId = new('a', 64);

    public static async Task RunVncConsoleProxyRegressionTestsAsync()
    {
        await VerifyIngressAsync();
        await VerifyForwardingAsync();
        await VerifyTicketAndPolicyAsync();
        await VerifyResponseFilteringAsync();
        await VerifyErrorsAndCancellationAsync();
        await VncConsoleYarpTransportRegressionTests.RunAsync();
    }

    private static async Task VerifyIngressAsync()
    {
        (string Name, Action<DefaultHttpContext> Change)[] rejected =
        [
            ("HTTP", context => context.Request.Scheme = "http"),
            ("POST", context => context.Request.Method = "POST"),
            ("DELETE", context => context.Request.Method = "DELETE"),
            ("not WebSocket", context => context.Features.Set<IHttpWebSocketFeature>(new WebSocketFeature(false))),
            ("missing Origin", context => context.Request.Headers.Remove("Origin")),
            ("foreign Origin", context => context.Request.Headers.Origin = "https://other.invalid"),
            ("insecure Origin", context => context.Request.Headers.Origin = "http://control.invalid:7443"),
            ("different port", context => context.Request.Headers.Origin = "https://control.invalid:7444"),
            ("opaque Origin", context => context.Request.Headers.Origin = "null"),
            ("multiple Origins", context => context.Request.Headers.Origin = new StringValues(["https://control.invalid:7443", "https://other.invalid"])),
            ("query token", context => context.Request.QueryString = new QueryString("?token=" + _clientSecret)),
            ("unrelated query", context => context.Request.QueryString = new QueryString("?mode=binary")),
            ("body", context => context.Request.ContentLength = 1),
            ("Transfer-Encoding", context => context.Request.Headers.TransferEncoding = "chunked"),
            ("missing cookie", context => context.Request.Headers.Remove("Cookie")),
        ];
        foreach ((string name, Action<DefaultHttpContext> change) in rejected)
        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            change(context);
            await fixture.Proxy.ProxyAsync(context);
            Assert(context.Response.StatusCode == 404 && fixture.Forwarder.Calls == 0 && fixture.Registry.Lookups == 0, $"Invalid console ingress ({name}) must reject before node lookup or forwarding.");
            Assert(await fixture.Tickets.TakeAsync(ticket.Token, default) is not null, $"Invalid console ingress ({name}) must not consume the ticket.");
            Assert(context.Response.Body.Length == 0, "Ingress rejection must not disclose a response body.");
        }

        Console.WriteLine("PASS VNC YARP: HTTPS, GET/CONNECT ingress, WebSocket, same Origin, no query/body and pre-consumption rejection");
    }

    private static async Task VerifyForwardingAsync()
    {
        foreach (bool http2 in new[] { false, true })
        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token, http2);
            using CancellationTokenSource cancellation = new();
            context.RequestAborted = cancellation.Token;
            context.Request.Headers.Authorization = "Bearer " + _clientSecret;
            context.Request.Headers["x-kvm-console-session"] = _clientSecret;
            context.Request.Headers["x-kvmcontrol-token"] = _clientSecret;
            context.Request.Headers["X-Forwarded-For"] = "203.0.113.1";
            context.Request.Headers["Forwarded"] = "host=untrusted.invalid";
            context.Request.Headers["traceparent"] = _clientSecret;
            context.Request.Headers["baggage"] = _clientSecret;
            context.Request.Headers["Sec-WebSocket-Unrecognized"] = _clientSecret;
            context.Request.Headers["X-Future-Header"] = _clientSecret;
            context.Request.Headers.Accept = "application/json";
            context.Request.Headers["Sec-WebSocket-Protocol"] = "binary";
            context.Request.Headers["Sec-WebSocket-Extensions"] = "permessage-deflate";
            await fixture.Proxy.ProxyAsync(context);
            ForwardedRequest request = fixture.Forwarder.Request ?? throw new InvalidOperationException("A valid console request did not reach YARP.");
            Assert(fixture.Forwarder.Calls == 1 && fixture.Registry.Lookups == 1, "Each valid GET or HTTP/2 CONNECT must forward once.");
            Assert(request.Destination == "https://node.invalid:7226/" && request.Uri == new Uri("https://node.invalid:7226/consoles"), "The Cluster target must use the registry authority and fixed /consoles path without query.");
            Assert(request.Config.Version == HttpVersion.Version11 && request.Config.VersionPolicy == HttpVersionPolicy.RequestVersionExact, "Cluster forwarding must require HTTP/1.1 exact, including HTTP/2 CONNECT ingress.");
            Assert(request.CancellationToken == cancellation.Token, "YARP must receive RequestAborted.");
            Assert(request.Body.Length == 0, "YARP must receive no request content.");
            Assert(request.Headers["Authorization"].SequenceEqual(["Bearer " + _rpcToken]) && request.Headers["x-kvm-console-session"].SequenceEqual([_sessionId]), "Browser credentials must be replaced by single current RPC authorization and Cluster session headers.");
            HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase)
            {
                "Connection", "Upgrade", "Sec-WebSocket-Key", "Sec-WebSocket-Version", "Sec-WebSocket-Protocol", "Sec-WebSocket-Extensions", "Authorization", "x-kvm-console-session",
            };
            Assert(request.Headers.Keys.All(allowed.Contains), "Only the explicit handshake and node authentication header allowlist may reach Cluster.");
            Assert(request.Headers["Sec-WebSocket-Protocol"].SequenceEqual(["binary"]) && request.Headers["Sec-WebSocket-Extensions"].SequenceEqual(["permessage-deflate"]), "Required protocol and extension negotiation must survive the request transform.");
            Assert(request.Headers.Values.SelectMany(values => values).All(value => !value.Contains(_clientSecret, StringComparison.Ordinal) && !value.Contains(ticket.Token, StringComparison.Ordinal) && !value.Contains(_password, StringComparison.Ordinal)), "No browser secret, ticket cookie or VNC password may reach Cluster.");
            Assert(context.Response.Headers.SetCookie.Any(value => value?.StartsWith("kvm-console-ticket=;", StringComparison.Ordinal) == true && value.Contains("path=/api/v1/consoles", StringComparison.OrdinalIgnoreCase)), "A taken ticket must clear its browser cookie at the exact console path.");
            Assert(await fixture.Tickets.TakeAsync(ticket.Token, default) is null, "Forwarding must consume the ticket.");
        }

        Console.WriteLine("PASS VNC YARP: GET and HTTP/2 CONNECT, fixed Cluster URI, HTTP/1.1 exact, cancellation and strict request header allowlist");
    }

    private static async Task VerifyTicketAndPolicyAsync()
    {
        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext[] contexts = Enumerable.Range(0, 24).Select(_ => CreateContext(ticket.Token)).ToArray();
            await Task.WhenAll(contexts.Select(context => Task.Run(() => fixture.Proxy.ProxyAsync(context))));
            Assert(fixture.Forwarder.Calls == 1 && contexts.Count(context => context.Response.StatusCode == 404) == 23, "Concurrent ticket replay must have exactly one forwarding winner.");
            DefaultHttpContext replay = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(replay);
            Assert(replay.Response.StatusCode == 404 && fixture.Forwarder.Calls == 1, "A consumed ticket must never forward again.");
        }

        NodeConnection?[] denied =
        [
            null,
            new("other-node", "https://node.invalid:7226", false, _rpcToken),
            new("node-a", "https://node.invalid:7226", false, _rpcToken, Maintenance: true),
            new("node-a", "https://node.invalid:7226", false, " "),
        ];
        foreach (NodeConnection? connection in denied)
        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            fixture.Registry.Connection = connection;
            DefaultHttpContext context = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(context);
            Assert(context.Response.StatusCode == 404 && fixture.Forwarder.Calls == 0, "A removed, unavailable, maintenance or credential-less node must reject without transport.");
            Assert(await fixture.Tickets.TakeAsync(ticket.Token, default) is null, "Policy rejection after Take must not restore the one-use ticket.");
        }

        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            fixture.Registry.Connection = new("node-a", "https://new-node.invalid:7444/", false, "rotated-node-rpc");
            await fixture.Proxy.ProxyAsync(CreateContext(ticket.Token));
            Assert(fixture.Forwarder.Request?.Uri == new Uri("https://new-node.invalid:7444/consoles") && fixture.Forwarder.Request.Headers["Authorization"].SequenceEqual(["Bearer rotated-node-rpc"]), "Ticket redemption must resolve the current node address and credential, not a creation-time snapshot.");
        }

        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket.Token))).ToLowerInvariant();
            VncConsoleTicket expired = new("node-a", "vm-a", _sessionId, DateTimeOffset.UtcNow.AddSeconds(-1));
            await fixture.Memory.SetStringAsync($"{fixture.Prefix}:vnc:{hash}", JsonSerializer.Serialize(expired, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            DefaultHttpContext context = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(context);
            Assert(context.Response.StatusCode == 404 && fixture.Forwarder.Calls == 0 && fixture.Registry.Lookups == 0, "Expired tickets must not reach registry or transport.");
            DefaultHttpContext missing = CreateContext("not-an-issued-ticket");
            await fixture.Proxy.ProxyAsync(missing);
            Assert(missing.Response.StatusCode == 404 && fixture.Forwarder.Calls == 0, "Unknown tickets must not reach transport.");
        }

        Console.WriteLine("PASS VNC YARP: atomic ticket consumption, replay/expiry, current node resolution and maintenance rejection");
    }

    private static async Task VerifyResponseFilteringAsync()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.SwitchingProtocols, HttpStatusCode.OK, HttpStatusCode.Found, HttpStatusCode.Unauthorized, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError })
        {
            Fixture fixture = new();
            fixture.Forwarder.OnSendAsync = async (context, transformer, cancellationToken) =>
            {
                using HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("Connection", "Upgrade");
                response.Headers.TryAddWithoutValidation("Upgrade", "websocket");
                response.Headers.TryAddWithoutValidation("Sec-WebSocket-Accept", "public-handshake-value");
                response.Headers.TryAddWithoutValidation("Sec-WebSocket-Protocol", "binary");
                response.Headers.TryAddWithoutValidation("Sec-WebSocket-Extensions", "permessage-deflate");
                response.Headers.TryAddWithoutValidation("Set-Cookie", "upstream=" + _clientSecret);
                response.Headers.TryAddWithoutValidation("Location", "https://untrusted.invalid/" + _clientSecret);
                response.Headers.TryAddWithoutValidation("Server", _clientSecret);
                response.Headers.TryAddWithoutValidation("Authorization", _rpcToken);
                response.Headers.TryAddWithoutValidation("Sec-WebSocket-Future", _clientSecret);
                response.Headers.TryAddWithoutValidation("x-kvm-console-session", _sessionId);
                if (status != HttpStatusCode.SwitchingProtocols)
                {
                    response.Content = new StringContent(_clientSecret + _rpcToken + _password);
                }

                bool copyBody = await transformer.TransformResponseAsync(context, response, cancellationToken);
                if (status == HttpStatusCode.SwitchingProtocols)
                {
                    Assert(copyBody, "A successful 101 handshake must remain eligible for YARP upgrade.");
                    HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase)
                    {
                        "Connection", "Upgrade", "Sec-WebSocket-Key", "Sec-WebSocket-Version", "Sec-WebSocket-Protocol", "Sec-WebSocket-Extensions", "Sec-WebSocket-Accept",
                    };
                    Assert(response.Headers.All(header => allowed.Contains(header.Key)), "Successful upstream responses must use the strict handshake response header allowlist.");
                    Assert(context.Response.Headers["Sec-WebSocket-Accept"] == "public-handshake-value" && context.Response.Headers["Sec-WebSocket-Protocol"] == "binary", "The response transform must retain required WebSocket accept and protocol headers.");
                }
                else
                {
                    Assert(!copyBody && context.Response.StatusCode == 502, "Every non-101 upstream response must reject body copying and become a sanitized 502.");
                }

                return ForwarderError.None;
            };
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(context);
            if (fixture.Forwarder.CallbackException is not null)
            {
                throw new InvalidOperationException("The response-transform inspection failed.", fixture.Forwarder.CallbackException);
            }

            Assert(fixture.Forwarder.Calls == 1 && context.Response.Body.Length == 0, "Response filtering must execute without leaking an upstream response body.");
            Assert(context.Response.Headers.All(header => header.Value.All(value => value is null || (!value.Contains(_clientSecret, StringComparison.Ordinal) && !value.Contains(_rpcToken, StringComparison.Ordinal) && !value.Contains(_sessionId, StringComparison.Ordinal)))), "Upstream error, authentication, cookie, redirect and extension headers must not expose sensitive values.");
        }

        Console.WriteLine("PASS VNC YARP: 101-only response transform, handshake allowlist and no upstream error body/cookie/header disclosure");
    }

    private static async Task VerifyErrorsAndCancellationAsync()
    {
        foreach (ForwarderError error in new[] { ForwarderError.Request, ForwarderError.RequestTimedOut, ForwarderError.UpgradeResponseDestination })
        {
            Fixture fixture = new();
            fixture.Forwarder.OnSendAsync = (_, _, _) => Task.FromResult(error);
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(context);
            Assert(context.Response.StatusCode == 502 && context.Response.Body.Length == 0 && fixture.Logger.Messages.Count == 1, "YARP failures must return an empty 502 and log only a failure category.");
            Assert(fixture.Logger.Messages.Single().Contains(error.ToString(), StringComparison.Ordinal), "The YARP error category must remain diagnosable.");
            Assert(fixture.Logger.Exceptions.IsEmpty, "YARP failure logs must not retain exception details.");
            Assert(await fixture.Tickets.TakeAsync(ticket.Token, default) is null, "A failed forward must not restore its ticket.");
        }

        {
            Fixture fixture = new();
            fixture.Forwarder.OnSendAsync = (_, _, _) => throw new InvalidOperationException(_clientSecret + _rpcToken + _password);
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            await fixture.Proxy.ProxyAsync(context);
            Assert(context.Response.StatusCode == 502 && context.Response.Body.Length == 0, "Thrown forwarding failures must not escape or disclose exception bodies.");
            Assert(fixture.Logger.Messages.Single().Contains(nameof(InvalidOperationException), StringComparison.Ordinal) && fixture.Logger.Exceptions.IsEmpty, "Thrown errors must log only their sanitized type, not the exception.");
            Assert(fixture.Logger.Messages.All(message => !message.Contains(_clientSecret, StringComparison.Ordinal) && !message.Contains(_rpcToken, StringComparison.Ordinal) && !message.Contains(_password, StringComparison.Ordinal)), "Logs must not contain credential or error-message secrets.");
        }

        foreach (bool throwCancellation in new[] { false, true })
        {
            Fixture fixture = new();
            using CancellationTokenSource cancellation = new();
            fixture.Forwarder.OnSendAsync = (_, _, token) =>
            {
                cancellation.Cancel();
                if (throwCancellation)
                {
                    token.ThrowIfCancellationRequested();
                }

                return Task.FromResult(ForwarderError.RequestCanceled);
            };
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            context.RequestAborted = cancellation.Token;
            await fixture.Proxy.ProxyAsync(context);
            Assert(fixture.Forwarder.Calls == 1 && context.Response.StatusCode != 502 && fixture.Logger.Messages.IsEmpty, "Expected forward cancellation must neither escape, become 502 nor produce failure logs.");
        }

        {
            Fixture fixture = new();
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();
            DefaultHttpContext context = CreateContext(ticket.Token);
            context.RequestAborted = cancellation.Token;
            await fixture.Proxy.ProxyAsync(context);
            Assert(fixture.Forwarder.Calls == 0 && fixture.Logger.Messages.IsEmpty && context.Response.StatusCode != 502, "Cancellation during ticket Take must be handled by the outer boundary before forwarding.");
            Assert(await fixture.Tickets.TakeAsync(ticket.Token, default) is not null, "Cancellation before ticket Take acquires its lock must not consume the ticket.");
        }

        {
            Fixture fixture = new();
            RequestLifetimeFeature lifetime = new();
            fixture.Forwarder.OnSendAsync = (context, _, _) =>
            {
                context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
                return Task.FromResult(ForwarderError.UpgradeResponseDestination);
            };
            VncTicketCreation ticket = await fixture.CreateTicketAsync();
            DefaultHttpContext context = CreateContext(ticket.Token);
            context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
            await fixture.Proxy.ProxyAsync(context);
            Assert(lifetime.Aborted && context.Response.StatusCode != 502, "A forwarding failure after upgrade must abort the connection rather than rewrite started headers.");
        }

        Console.WriteLine("PASS VNC YARP: sanitized forwarding failures, post-upgrade abort, RequestAborted and ticket-Take cancellation");
    }

    private static DefaultHttpContext CreateContext(string ticket, bool http2 = false)
    {
        DefaultHttpContext context = new();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("control.invalid", 7443);
        context.Request.Path = "/api/v1/consoles";
        context.Request.Protocol = http2 ? "HTTP/2" : "HTTP/1.1";
        context.Request.Method = http2 ? "CONNECT" : "GET";
        context.Request.Headers.Origin = "https://control.invalid:7443";
        context.Request.Headers.Cookie = $"kvm-console-ticket={ticket}; unrelated={_clientSecret}";
        context.Request.Headers["Sec-WebSocket-Version"] = "13";
        if (!http2)
        {
            context.Request.Headers.Connection = "Upgrade";
            context.Request.Headers.Upgrade = "websocket";
            context.Request.Headers["Sec-WebSocket-Key"] = "dGhlIHNhbXBsZSBub25jZQ==";
        }

        context.Features.Set<IHttpWebSocketFeature>(new WebSocketFeature(true));
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Tickets = new(Memory, Options.Create(new CacheOptions { InstanceName = Prefix }));
            Proxy = new(Registry, Tickets, Forwarder, Logger);
        }

        public string Prefix { get; } = $"VncYarpRegression-{Guid.NewGuid():N}";

        public MemoryDistributedCache Memory { get; } = new(Options.Create(new MemoryDistributedCacheOptions()));

        public VncConsoleTicketStore Tickets { get; }

        public MutableNodeRegistry Registry { get; } = new();

        public RecordingForwarder Forwarder { get; } = new();

        public RecordingLogger Logger { get; } = new();

        public VncConsoleProxy Proxy { get; }

        public Task<VncTicketCreation> CreateTicketAsync()
        {
            return Tickets.CreateAsync("node-a", "vm-a", _sessionId, _password, default);
        }
    }

    private sealed class MutableNodeRegistry : INodeRegistry
    {
        private int _lookups;

        public NodeConnection? Connection { get; set; } = new("node-a", "https://node.invalid:7226/", false, _rpcToken);

        public int Lookups => _lookups;

        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return Connection is null ? [] : [Connection];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            Interlocked.Increment(ref _lookups);
            connection = Connection;
            return connection is not null && string.Equals(connection.Name, name, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed record ForwardedRequest(string Destination, ForwarderRequestConfig Config, Uri? Uri, byte[] Body, Dictionary<string, string[]> Headers, CancellationToken CancellationToken);

    private sealed class RecordingForwarder : IHttpForwarder
    {
        private int _calls;

        public int Calls => _calls;

        public ForwardedRequest? Request { get; private set; }

        public Exception? CallbackException { get; private set; }

        public Func<HttpContext, HttpTransformer, CancellationToken, Task<ForwarderError>>? OnSendAsync { get; set; }

        public ValueTask<ForwarderError> SendAsync(HttpContext context, string destinationPrefix, HttpMessageInvoker httpClient, ForwarderRequestConfig requestConfig, HttpTransformer transformer)
        {
            throw new InvalidOperationException("The proxy must explicitly forward RequestAborted.");
        }

        public async ValueTask<ForwarderError> SendAsync(HttpContext context, string destinationPrefix, HttpMessageInvoker httpClient, ForwarderRequestConfig requestConfig, HttpTransformer transformer, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            using HttpRequestMessage request = new(HttpMethod.Get, destinationPrefix)
            {
                Content = new ByteArrayContent([]),
            };
            request.Content.Headers.TryAddWithoutValidation("X-Content-Secret", _clientSecret);
            request.Headers.TryAddWithoutValidation("X-Preexisting-Secret", _clientSecret);
            request.Headers.Connection.Add("Upgrade");
            request.Headers.Upgrade.ParseAdd("websocket");
            await transformer.TransformRequestAsync(context, request, destinationPrefix, cancellationToken);
            Assert(request.Content?.Headers.Any() != true, "Request content headers must not bypass the header allowlist.");
            byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Request = new(destinationPrefix, requestConfig, request.RequestUri, body, request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase), cancellationToken);
            try
            {
                return OnSendAsync is null ? ForwarderError.None : await OnSendAsync(context, transformer, cancellationToken);
            }
            catch (Exception exception)
            {
                CallbackException = exception;
                throw;
            }
        }
    }

    private sealed class WebSocketFeature(bool isWebSocketRequest) : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest { get; } = isWebSocketRequest;

        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            throw new InvalidOperationException("YARP, not the gateway, must own WebSocket upgrade.");
        }
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class RequestLifetimeFeature : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }

        public bool Aborted { get; private set; }

        public void Abort()
        {
            Aborted = true;
        }
    }

    private sealed class RecordingLogger : ILogger<VncConsoleProxy>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ConcurrentQueue<Exception> Exceptions { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (exception is not null)
            {
                Exceptions.Enqueue(exception);
            }
        }
    }
}

using Control.Model;
using Control.Model.Options;
using Control.Resources;
using Control.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Yarp.ReverseProxy.Forwarder;

public static class VncConsoleYarpTransportRegressionTests
{
    private const string _rpcToken = "transport-node-rpc-secret";
    private const string _secret = "transport-upstream-secret";

    public static async Task RunAsync()
    {
        // Both servers, TLS keys and cache are private fixtures; no product host, database or VM is started.
        using RSA key = RSA.Create(2048);
        CertificateRequest certificateRequest = new("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(names.Build());
        using X509Certificate2 generated = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));

        // SChannel needs a PFX-imported key handle for the local TLS server. No certificate file is written.
        byte[] pfx = generated.Export(X509ContentType.Pfx);
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(pfx, null);
        CryptographicOperations.ZeroMemory(pfx);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(45));
        ConcurrentQueue<RequestSnapshot> upstream = new();
        ConcurrentQueue<(string Method, string Protocol)> ingress = new();
        int redirectCalls = 0;
        await using WebApplication node = CreateApplication(certificate);
        node.UseWebSockets();
        node.Map("/consoles", async context =>
        {
            upstream.Enqueue(new(context.Request.Method, context.Request.Protocol, context.Request.Path.Value, context.Request.QueryString.Value, context.Request.ContentLength, context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase)));
            string? session = context.Request.Headers["x-kvm-console-session"];
            context.Response.Headers["X-Upstream-Secret"] = _secret;
            context.Response.Headers.SetCookie = "python=" + _secret;
            if (session == new string('2', 64))
            {
                context.Response.StatusCode = 401;
                await context.Response.WriteAsync(_secret, context.RequestAborted);
                return;
            }

            if (session == new string('3', 64))
            {
                context.Response.StatusCode = 302;
                context.Response.Headers.Location = "/redirect-target";
                await context.Response.WriteAsync(_secret, context.RequestAborted);
                return;
            }

            if (session == new string('4', 64))
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/plain";
                context.Response.Headers.ContentEncoding = "gzip";
                await context.Response.WriteAsync(_secret, context.RequestAborted);
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync("binary");
            byte[] buffer = new byte[4096];
            while (true)
            {
                ValueWebSocketReceiveResult received = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "fixture complete", context.RequestAborted);
                    return;
                }

                await socket.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, context.RequestAborted);
            }
        });
        node.Map("/redirect-target", context =>
        {
            Interlocked.Increment(ref redirectCalls);
            return context.Response.WriteAsync(_secret);
        });
        await node.StartAsync(deadline.Token);
        string nodeAddress = node.Urls.Single();
        MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        VncConsoleTicketStore tickets = new(memory, Options.Create(new CacheOptions { InstanceName = $"VncTransport-{Guid.NewGuid():N}" }));
        await using WebApplication gateway = CreateApplication(certificate);
        VncConsoleProxy proxy = new(new FixtureRegistry(new("fixture", nodeAddress, true, _rpcToken)), tickets, gateway.Services.GetRequiredService<IHttpForwarder>(), NullLogger<VncConsoleProxy>.Instance);
        gateway.UseWebSockets();
        gateway.Map("/api/v1/consoles", async context =>
        {
            ingress.Enqueue((context.Request.Method, context.Request.Protocol));
            using Activity activity = new("vnc-yarp-fixture");
            activity.Start();
            await proxy.ProxyAsync(context);
        });
        try
        {
            await gateway.StartAsync(deadline.Token);
            string gatewayAddress = gateway.Urls.Single();
            using SocketsHttpHandler handler = new()
            {
                UseProxy = false,
                UseCookies = false,
                AllowAutoRedirect = false,
                SslOptions = new() { RemoteCertificateValidationCallback = (_, remote, _, errors) => MatchesCertificate(remote, errors, certificate) },
            };
            using HttpMessageInvoker invoker = new(handler, disposeHandler: false);
            foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
            {
                VncTicketCreation ticket = await tickets.CreateAsync("fixture", "fixture-vm", new string('1', 64), _secret, deadline.Token);
                using ClientWebSocket socket = new();
                socket.Options.HttpVersion = version;
                socket.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                socket.Options.CollectHttpResponseDetails = true;
                socket.Options.AddSubProtocol("binary");
                socket.Options.SetRequestHeader("Origin", gatewayAddress);
                socket.Options.SetRequestHeader("Cookie", $"kvm-console-ticket={ticket.Token}; unrelated={_secret}");
                socket.Options.SetRequestHeader("Authorization", "Bearer " + _secret);
                socket.Options.SetRequestHeader("x-kvm-console-session", _secret);
                socket.Options.SetRequestHeader("Sec-WebSocket-Future", _secret);
                socket.Options.SetRequestHeader("X-Extra", _secret);
                await socket.ConnectAsync(new Uri(gatewayAddress.Replace("https://", "wss://", StringComparison.Ordinal) + "/api/v1/consoles"), invoker, deadline.Token);
                Assert(socket.SubProtocol == "binary", "Real YARP forwarding must preserve negotiated WebSocket subprotocols.");
                Assert(socket.HttpResponseHeaders is not null && !socket.HttpResponseHeaders.ContainsKey("X-Upstream-Secret") && socket.HttpResponseHeaders["Set-Cookie"].All(value => !value.Contains(_secret, StringComparison.Ordinal)), "A real 101 response must not leak upstream custom headers or cookies.");
                byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("real-yarp-binary-transport-", 700)));
                await socket.SendAsync(payload.AsMemory(0, 1000), WebSocketMessageType.Binary, false, deadline.Token);
                await socket.SendAsync(payload.AsMemory(1000), WebSocketMessageType.Binary, true, deadline.Token);
                byte[] received = new byte[payload.Length];
                int offset = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(received.AsMemory(offset), deadline.Token);
                    Assert(result.MessageType == WebSocketMessageType.Binary, "The upgraded channel must preserve binary message type.");
                    offset += result.Count;
                }
                while (!result.EndOfMessage);
                Assert(offset == payload.Length && received.SequenceEqual(payload), "Real YARP must preserve fragmented bidirectional WebSocket bytes.");
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "fixture complete", deadline.Token);
                Assert(await tickets.TakeAsync(ticket.Token, deadline.Token) is null, "Real transport must consume its ticket.");
            }

            using HttpClient client = new(handler, disposeHandler: false);
            foreach (char session in new[] { '2', '3', '4' })
            {
                VncTicketCreation ticket = await tickets.CreateAsync("fixture", "fixture-vm", new string(session, 64), _secret, deadline.Token);
                using HttpRequestMessage request = new(HttpMethod.Get, gatewayAddress + "/api/v1/consoles")
                {
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                };
                request.Headers.TryAddWithoutValidation("Origin", gatewayAddress);
                request.Headers.TryAddWithoutValidation("Cookie", "kvm-console-ticket=" + ticket.Token);
                request.Headers.TryAddWithoutValidation("Connection", "Upgrade");
                request.Headers.TryAddWithoutValidation("Upgrade", "websocket");
                request.Headers.TryAddWithoutValidation("Sec-WebSocket-Version", "13");
                request.Headers.TryAddWithoutValidation("Sec-WebSocket-Key", "dGhlIHNhbXBsZSBub25jZQ==");
                using HttpResponseMessage response = await client.SendAsync(request, deadline.Token);
                Assert(response.StatusCode == HttpStatusCode.BadGateway && (await response.Content.ReadAsByteArrayAsync(deadline.Token)).Length == 0, "Actual YARP must suppress non-handshake error, redirect and compressed response bodies.");
                Assert(!response.Headers.Contains("X-Upstream-Secret") && !response.Headers.Contains("Location") && response.Headers.All(header => header.Value.All(value => !value.Contains(_secret, StringComparison.Ordinal))), "Actual rejected responses must not disclose upstream cookie, redirect or custom headers.");
            }

            Assert(redirectCalls == 0, "The Cluster HTTP handler must not follow redirects.");
            Assert(ingress.Contains(("GET", "HTTP/1.1")) && ingress.Contains(("CONNECT", "HTTP/2")), "Transport evidence must include real GET and HTTP/2 extended CONNECT ingress.");
            Assert(upstream.Count == 5, "Each real request must reach exactly one Cluster handshake.");
            HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase)
            {
                "Host", "Connection", "Upgrade", "Sec-WebSocket-Key", "Sec-WebSocket-Version", "Sec-WebSocket-Protocol", "Sec-WebSocket-Extensions", "Authorization", "x-kvm-console-session",
            };
            foreach (RequestSnapshot request in upstream)
            {
                Assert(request.Method == "GET" && request.Protocol == "HTTP/1.1" && request.Path == "/consoles" && string.IsNullOrEmpty(request.Query) && request.ContentLength is null or 0, "Both ingress protocols must become bodyless HTTP/1.1 GET /consoles upstream handshakes.");
                Assert(request.Headers.Keys.All(allowed.Contains) && request.Headers["Authorization"].SequenceEqual(["Bearer " + _rpcToken]), "Real handler must strip cookies, Origin, trace propagation, browser credentials and unknown handshake headers.");
                Assert(request.Headers.Values.SelectMany(values => values).All(value => value is null || !value.Contains(_secret, StringComparison.Ordinal)), "Real wire requests must not expose browser or upstream secret markers.");
            }

            Console.WriteLine("PASS VNC YARP transport: isolated TLS loopback, real HTTP/1.1 GET + HTTP/2 CONNECT, fragmented binary echo, 101 filtering and non-101 body/header isolation");
        }
        finally
        {
            using CancellationTokenSource shutdown = new(TimeSpan.FromSeconds(5));
            await gateway.StopAsync(shutdown.Token);
            await node.StopAsync(shutdown.Token);
        }
    }

    private static WebApplication CreateApplication(X509Certificate2 certificate)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Development,
            ContentRootPath = Path.GetTempPath(),
            ApplicationName = typeof(VncConsoleYarpTransportRegressionTests).Assembly.GetName().Name,
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            listen.UseHttps(certificate);
        }));
        builder.Services.AddHttpForwarder();
        return builder.Build();
    }

    private static bool MatchesCertificate(X509Certificate? remote, SslPolicyErrors errors, X509Certificate2 expected)
    {
        return remote is not null && remote.GetCertHashString() == expected.GetCertHashString() && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record RequestSnapshot(string Method, string Protocol, string? Path, string? Query, long? ContentLength, Dictionary<string, string?[]> Headers);

    private sealed class FixtureRegistry(NodeConnection node) : INodeRegistry
    {
        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return [node];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = name == node.Name ? node : null;
            return connection is not null;
        }
    }
}

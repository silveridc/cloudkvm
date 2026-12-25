extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Yarp.ReverseProxy.Forwarder;

public static class WebsockifyClusterRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _replacementUuid = "22222222-2222-4222-8222-222222222222";
    private const string _rpcToken = "websockify-cluster-regression-rpc";
    private const int _vncPort = 5927;
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    public static async Task RunWebsockifyClusterRegressionTestsAsync()
    {
        await VerifyTokenStoreAsync();
        await VerifyCallbackAsync();
        await VerifyStartupFailureAndRetryAsync();
        await VerifyStopOwnershipAsync();
        await VerifySessionIdentityAsync();
        await VerifyCancelledPreflightAsync();
    }

    private static async Task VerifyTokenStoreAsync()
    {
        WebsockifyTokenStore store = new();
        VncConsoleSession session = CreateSession();
        store.Register(session, CancellationToken.None);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int?>[] consumers = Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return store.Take(session.Id);
        })).ToArray();
        start.SetResult();
        int?[] results = await Task.WhenAll(consumers).WaitAsync(_timeout);
        Assert(results.Count(port => port == _vncPort) == 1 && results.Count(port => port is null) == 63, "A token must have exactly one atomic consumer returning the registered VNC port.");
        Assert(store.Take(session.Id) is null, "A consumed token must reject replay.");

        VncConsoleSession expired = CreateSession(DateTimeOffset.UtcNow.AddMinutes(-1));
        store.Register(expired, CancellationToken.None);
        Assert(store.Take(expired.Id) is null, "An expired token must not return a port.");
        store.Register(new VncConsoleSession(expired.Id, "vm", _uuid, DateTimeOffset.UtcNow.AddMinutes(1), _vncPort), CancellationToken.None);
        Assert(store.Take(expired.Id) == _vncPort, "Taking an expired token must remove its entry.");

        using CancellationTokenSource cancelled = new();
        VncConsoleSession cancelledSession = CreateSession();
        store.Register(cancelledSession, cancelled.Token);
        cancelled.Cancel();
        Assert(store.Take(cancelledSession.Id) is null, "Cancellation after registration must prevent token consumption.");
        store.Register(cancelledSession, CancellationToken.None);
        Assert(store.Take(cancelledSession.Id) == _vncPort, "Taking a cancelled token must remove its entry.");

        VncConsoleSession removed = CreateSession();
        VncConsoleSession retained = CreateSession();
        store.Register(removed, CancellationToken.None);
        store.Register(retained, CancellationToken.None);
        store.Remove(removed.Id);
        store.Remove(removed.Id);
        Assert(store.Take(removed.Id) is null && store.Take(retained.Id) == _vncPort, "Removal must be idempotent and preserve unrelated tokens.");
        await ExpectAsync<OperationCanceledException>(() =>
        {
            store.Register(removed, cancelled.Token);
            return Task.CompletedTask;
        });
        store.Register(removed, CancellationToken.None);
        Assert(store.Take(removed.Id) == _vncPort, "A cancelled registration must not create an entry.");

        foreach (string invalid in new[] { string.Empty, new string('a', 63), new string('a', 65), new string('A', 64), new string('g', 64), "../" + session.Id })
        {
            Assert(!WebsockifyTokenStore.IsSessionId(invalid) && store.Take(invalid) is null, "Malformed or decorated session IDs must be rejected.");
        }

        Console.WriteLine("PASS websockify Cluster: 64-way atomic token consumption, replay, expiry, cancellation and isolated removal");
    }

    private static async Task VerifyCallbackAsync()
    {
        await using DaemonFixture fixture = new();
        await fixture.Daemon.StartAsync(CancellationToken.None);
        Assert(fixture.Runner.Attempts.Count == 0, "Hosted startup must not launch websockify eagerly.");
        WebsockifyEndpoint endpoint = await fixture.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout);
        StartAttempt attempt = fixture.Runner.Attempts.Single();
        Uri unknown = CallbackUri(attempt.TokenSource, NewToken());
        Assert(fixture.Options.WebsockifyCallbackPort == 0 && unknown.Port is > 0 and <= 65535, "Callback port zero must resolve to a real allocated port before starting websockify.");
        Assert(unknown.Scheme == "http" && unknown.Host == "127.0.0.1", "The callback must be private IPv4 loopback HTTP.");
        Assert(attempt.Executable == fixture.Options.WebsockifyPath && attempt.Port == fixture.Options.WebsockifyPort && endpoint.Port == attempt.Port, "Only the configured websockify executable and port may be passed to the runner.");
        Assert(endpoint.Exited == fixture.Runner.Processes.Single().Exited && !endpoint.Exited.IsCancellationRequested, "The endpoint must expose the owned process generation's exit token.");
        Assert(attempt.TokenSource.EndsWith("/%s", StringComparison.Ordinal), "JSONTokenApi must receive the literal token substitution placeholder.");
        await AssertStatusAsync(fixture.Client, unknown, HttpStatusCode.NotFound);

        VncConsoleSession session = CreateSession();
        fixture.Tokens.Register(session, CancellationToken.None);
        Uri target = CallbackUri(attempt.TokenSource, session.Id);
        await AssertStatusAsync(fixture.Client, new Uri(target.AbsoluteUri + "?host=203.0.113.7&port=22"), HttpStatusCode.NotFound);
        await AssertStatusAsync(fixture.Client, new Uri(target, "/internal/websockify/wrong-prefix/" + session.Id), HttpStatusCode.NotFound);
        using HttpResponseMessage reply = await fixture.Client.GetAsync(target);
        Assert(reply.StatusCode == HttpStatusCode.OK && reply.Version == HttpVersion.Version11, "The valid callback must return HTTP/1.1 200 after malformed requests were refused.");
        Assert(reply.Headers.CacheControl?.NoStore == true, "Callback responses must not be cached.");
        using JsonDocument json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        Assert(json.RootElement.EnumerateObject().Count() == 2 && json.RootElement.GetProperty("host").GetString() == "127.0.0.1" && json.RootElement.GetProperty("port").GetInt32() == _vncPort, "JSONTokenApi must receive only the fixed loopback host and the registered VNC port.");
        await AssertStatusAsync(fixture.Client, target, HttpStatusCode.NotFound);

        VncConsoleSession concurrent = CreateSession();
        fixture.Tokens.Register(concurrent, CancellationToken.None);
        Uri concurrentTarget = CallbackUri(attempt.TokenSource, concurrent.Id);
        HttpStatusCode[] statuses = await Task.WhenAll(Enumerable.Range(0, 24).Select(async _ =>
        {
            using HttpResponseMessage response = await fixture.Client.GetAsync(concurrentTarget);
            return response.StatusCode;
        })).WaitAsync(_timeout);
        Assert(statuses.Count(status => status == HttpStatusCode.OK) == 1 && statuses.Count(status => status == HttpStatusCode.NotFound) == 23, "Real concurrent HTTP callbacks must consume a token once.");

        VncConsoleSession expired = CreateSession(DateTimeOffset.UtcNow.AddMinutes(-1));
        fixture.Tokens.Register(expired, CancellationToken.None);
        await AssertStatusAsync(fixture.Client, CallbackUri(attempt.TokenSource, expired.Id), HttpStatusCode.NotFound);
        using CancellationTokenSource cancellation = new();
        VncConsoleSession cancelled = CreateSession();
        fixture.Tokens.Register(cancelled, cancellation.Token);
        cancellation.Cancel();
        await AssertStatusAsync(fixture.Client, CallbackUri(attempt.TokenSource, cancelled.Id), HttpStatusCode.NotFound);
        await fixture.Daemon.GetEndpointAsync(CancellationToken.None);
        Assert(fixture.Runner.Attempts.Count == 1, "A live daemon must be reused without starting another process.");
        Console.WriteLine("PASS websockify Cluster: real loopback callback, port 0 allocation, fixed JSON target, query/prefix/unknown/replay rejection");
    }

    private static async Task VerifyStartupFailureAndRetryAsync()
    {
        await using DaemonFixture fixture = new();
        InvalidOperationException failure = new("fixture daemon startup failure");
        fixture.Runner.StartFailure = failure;
        fixture.Runner.BeforeStartAsync = async attempt =>
        {
            await AssertStatusAsync(fixture.Client, CallbackUri(attempt.TokenSource, NewToken()), HttpStatusCode.NotFound);
        };
        Exception caught = await ExpectAsync<InvalidOperationException>(() => fixture.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout));
        Assert(ReferenceEquals(caught, failure), "Daemon startup failure must remain visible to its caller.");
        StartAttempt failed = fixture.Runner.Attempts.Single();
        Assert(fixture.Runner.Processes.Count == 0, "A failed start must not register a process as owned.");
        await AssertCallbackClosedAsync(CallbackUri(failed.TokenSource, NewToken()));

        fixture.Runner.StartFailure = null;
        await fixture.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout);
        StartAttempt retried = fixture.Runner.Attempts.Last();
        Assert(fixture.Runner.Attempts.Count == 2 && fixture.Runner.Processes.Count == 1, "Callback cleanup after failed startup must allow a later retry.");
        Uri oldTarget = CallbackUri(failed.TokenSource, NewToken());
        Uri newTarget = CallbackUri(retried.TokenSource, NewToken());
        Assert(oldTarget.AbsolutePath != newTarget.AbsolutePath, "A restarted callback must use a fresh private prefix.");
        await AssertStatusAsync(fixture.Client, new Uri(newTarget, oldTarget.AbsolutePath), HttpStatusCode.NotFound);
        VncConsoleSession session = CreateSession();
        fixture.Tokens.Register(session, CancellationToken.None);
        await AssertStatusAsync(fixture.Client, CallbackUri(retried.TokenSource, session.Id), HttpStatusCode.OK);
        Console.WriteLine("PASS websockify Cluster: failed startup closes its real callback, preserves the failure and permits retry");
    }

    private static async Task VerifyStopOwnershipAsync()
    {
        await using DaemonFixture first = new();
        await using DaemonFixture other = new();
        await first.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout);
        await other.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout);
        FakeProcess old = first.Runner.Processes.Single();
        old.SignalExit();
        WebsockifyEndpoint replacement = await first.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout);
        FakeProcess current = first.Runner.Processes.Last();
        Assert(first.Runner.Processes.Count == 2 && old.DisposeCalls == 1 && current.DisposeCalls == 0 && replacement.Exited == current.Exited, "Restart must dispose the exited owned generation and return its replacement.");
        Assert(first.Runner.Attempts.Select(attempt => attempt.TokenSource).Distinct(StringComparer.Ordinal).Count() == 1, "A process restart must preserve the still-live callback.");

        await first.Daemon.StopAsync(CancellationToken.None).WaitAsync(_timeout);
        await first.Daemon.StopAsync(CancellationToken.None).WaitAsync(_timeout);
        Assert(old.DisposeCalls == 1 && current.DisposeCalls == 1, "Repeated stop must dispose each owned process only once.");
        Assert(first.Runner.Attempts.All(attempt => attempt.StoppingToken.IsCancellationRequested), "Stop must cancel every owned runner's stopping token.");
        await AssertCallbackClosedAsync(CallbackUri(first.Runner.Attempts.Last().TokenSource, NewToken()));
        await ExpectAsync<OperationCanceledException>(() => first.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout));
        Assert(first.Runner.Attempts.Count == 2, "A stopped daemon must not launch another process.");

        FakeProcess unrelated = other.Runner.Processes.Single();
        Assert(unrelated.DisposeCalls == 0 && !unrelated.Exited.IsCancellationRequested, "Stopping one daemon must not dispose another daemon's process.");
        VncConsoleSession session = CreateSession();
        other.Tokens.Register(session, CancellationToken.None);
        await AssertStatusAsync(other.Client, CallbackUri(other.Runner.Attempts.Single().TokenSource, session.Id), HttpStatusCode.OK);
        other.Lifetime.StopApplication();
        Assert(other.Runner.Attempts.Single().StoppingToken.IsCancellationRequested, "ApplicationStopping must cancel the runner lifetime.");
        await ExpectAsync<OperationCanceledException>(() => other.Daemon.GetEndpointAsync(CancellationToken.None).WaitAsync(_timeout));
        await other.Daemon.StopAsync(CancellationToken.None).WaitAsync(_timeout);
        Assert(unrelated.DisposeCalls == 1, "The other daemon must dispose its own process when stopped.");
        Console.WriteLine("PASS websockify Cluster: process restart, idempotent stop, application lifetime and isolation of separately owned processes");
    }

    private static async Task VerifySessionIdentityAsync()
    {
        VirshFixture host = new();
        VncConsoleService console = host.CreateService();
        VncConsoleOpenResult opened = await console.OpenAsync("vm", CancellationToken.None);
        Assert(host.Commands.Where(command => command[0] is "qemu-monitor-command" or "vncdisplay").All(command => command[1] == _uuid), "Password setup and VNC display lookup must use the UUID resolved during opening.");
        host.Commands.Clear();
        host.ReturnReplacementIdentity = true;
        DefaultHttpContext context = CreateProxyContext(opened.SessionId, CancellationToken.None);
        await console.ProxyAsync(context).WaitAsync(_timeout);
        Assert(context.Response.StatusCode == StatusCodes.Status404NotFound, "A replacement UUID must reject the original session.");
        Assert(host.Commands.Count > 0 && host.Commands.All(command => command[^1] == _uuid), "Session preflight and cleanup must only look up the pinned UUID, never the reused name.");
        Assert(!host.Commands.Any(command => command[0] is "qemu-monitor-command" or "vncdisplay"), "A UUID mismatch must neither read the replacement's VNC port nor expire its password.");
        Assert(host.Forwarder.Calls == 0, "A replaced VM must not reach websockify forwarding.");
        host.ReturnReplacementIdentity = false;
        VncConsoleOpenResult next = await console.OpenAsync("vm", CancellationToken.None);
        Assert(next.SessionId != opened.SessionId, "Rejected preflight must release the per-VM and node session slots.");
        await console.ProxyAsync(CreateProxyContext(next.SessionId, CancellationToken.None)).WaitAsync(_timeout);
        Assert(host.Forwarder.Calls == 1 && host.Commands.Any(command => command[0] == "qemu-monitor-command" && command[1] == _uuid && command[^1] == "expire_password vnc now"), "Successful session cleanup must expire the password using the pinned UUID.");
        Assert(host.Tokens.Take(next.SessionId) is null, "Forwarding completion must remove its internal token.");
        Console.WriteLine("PASS websockify Cluster: UUID-pinned password/display/preflight/cleanup and rejection of a replacement VM");
    }

    private static async Task VerifyCancelledPreflightAsync()
    {
        VirshFixture host = new();
        VncConsoleService console = host.CreateService();
        VncConsoleOpenResult opened = await console.OpenAsync("vm", CancellationToken.None);
        host.Commands.Clear();
        host.BlockPreflight = true;
        using CancellationTokenSource cancellation = new();
        DefaultHttpContext context = CreateProxyContext(opened.SessionId, cancellation.Token);
        Task proxy = console.ProxyAsync(context);
        try
        {
            await host.PreflightStarted.Task.WaitAsync(_timeout);
            cancellation.Cancel();
            await proxy.WaitAsync(_timeout);
        }
        finally
        {
            cancellation.Cancel();
            await proxy.WaitAsync(_timeout);
        }

        Assert(host.CancelledPreflights == 1 && host.Forwarder.Calls == 0, "RequestAborted during preflight must finish normally without forwarding.");
        Assert(context.Response.StatusCode != StatusCodes.Status502BadGateway, "Local preflight cancellation must not become a gateway failure.");
        Assert(host.Commands.Any(command => command[0] == "qemu-monitor-command" && command[1] == _uuid && command[^1] == "expire_password vnc now"), "Cancelled preflight must still expire the original VM password.");
        Assert(host.Tokens.Take(opened.SessionId) is null, "Cancelled preflight must leave no internal token.");
        DefaultHttpContext replay = CreateProxyContext(opened.SessionId, CancellationToken.None);
        await console.ProxyAsync(replay).WaitAsync(_timeout);
        Assert(replay.Response.StatusCode == StatusCodes.Status404NotFound, "A session consumed by cancelled preflight must reject replay.");
        host.BlockPreflight = false;
        VncConsoleOpenResult retried = await console.OpenAsync("vm", CancellationToken.None);
        await console.ProxyAsync(CreateProxyContext(retried.SessionId, CancellationToken.None)).WaitAsync(_timeout);
        Assert(host.Forwarder.Calls == 1, "Cancelled preflight must release all slots for a later session.");
        Console.WriteLine("PASS websockify Cluster: preflight RequestAborted is observed, session/password/slots cleaned up and retry succeeds");
    }

    private static VncConsoleSession CreateSession(DateTimeOffset? expiresAt = null)
    {
        return new VncConsoleSession(NewToken(), "vm", _uuid, expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(1), _vncPort);
    }

    private static string NewToken()
    {
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    }

    private static Uri CallbackUri(string source, string token)
    {
        return new Uri(source.Replace("%s", token, StringComparison.Ordinal));
    }

    private static HttpClient CreateHttpClient()
    {
        return new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = _timeout,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
    }

    private static async Task AssertStatusAsync(HttpClient client, Uri uri, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await client.GetAsync(uri);
        Assert(response.StatusCode == expected, $"Expected callback status {expected}, received {response.StatusCode}.");
    }

    private static async Task AssertCallbackClosedAsync(Uri target)
    {
        using HttpClient client = CreateHttpClient();
        await ExpectAsync<HttpRequestException>(async () =>
        {
            using HttpResponseMessage response = await client.GetAsync(target);
        });
    }

    private static DefaultHttpContext CreateProxyContext(string sessionId, CancellationToken cancellationToken)
    {
        DefaultHttpContext context = new();
        context.Request.Scheme = "https";
        context.Request.Method = "GET";
        context.Request.Path = "/consoles";
        context.RequestAborted = cancellationToken;
        context.Request.Headers.Authorization = "Bearer " + _rpcToken;
        context.Request.Headers["x-kvm-console-session"] = sessionId;
        context.Features.Set<IHttpWebSocketFeature>(new WebSocketFeature());
        return context;
    }

    private static async Task<TException> ExpectAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException exception)
        {
            return exception;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class DaemonFixture : IAsyncDisposable
    {
        public DaemonFixture()
        {
            Daemon = new WebsockifyDaemon(Microsoft.Extensions.Options.Options.Create(Options), Tokens, Runner, Lifetime, NullLogger<WebsockifyDaemon>.Instance);
        }

        public VncOptions Options { get; } = new() { WebsockifyPath = "/fixture/websockify" };

        public WebsockifyTokenStore Tokens { get; } = new();

        public FakeRunner Runner { get; } = new();

        public FakeLifetime Lifetime { get; } = new();

        public WebsockifyDaemon Daemon { get; }

        public HttpClient Client { get; } = CreateHttpClient();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Daemon.DisposeAsync();
            }
            finally
            {
                Client.Dispose();
                Lifetime.Dispose();
                foreach (FakeProcess process in Runner.Processes)
                {
                    process.Exit.Dispose();
                }
            }
        }
    }

    private sealed record StartAttempt(string Executable, int Port, string TokenSource, CancellationToken StoppingToken);

    private sealed class FakeRunner : IWebsockifyProcessRunner
    {
        public List<StartAttempt> Attempts { get; } = [];

        public List<FakeProcess> Processes { get; } = [];

        public Exception? StartFailure { get; set; }

        public Func<StartAttempt, Task>? BeforeStartAsync { get; set; }

        public async Task<IWebsockifyProcess> StartAsync(string executable, int port, string tokenSource, CancellationToken stoppingToken, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StartAttempt attempt = new(executable, port, tokenSource, stoppingToken);
            Attempts.Add(attempt);
            if (BeforeStartAsync is not null)
            {
                await BeforeStartAsync(attempt);
            }

            if (StartFailure is not null)
            {
                throw StartFailure;
            }

            FakeProcess process = new(port);
            Processes.Add(process);
            return process;
        }
    }

    private sealed class FakeProcess(int port) : IWebsockifyProcess
    {
        public CancellationTokenSource Exit { get; } = new();

        public int Port { get; } = port;

        public CancellationToken Exited => Exit.Token;

        public int DisposeCalls { get; private set; }

        public void SignalExit()
        {
            Exit.Cancel();
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            Exit.Cancel();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
            _stopping.Cancel();
        }

        public void Dispose()
        {
            _stopping.Dispose();
        }
    }

    private sealed class VirshFixture
    {
        public List<string[]> Commands { get; } = [];

        public bool ReturnReplacementIdentity { get; set; }

        public bool BlockPreflight { get; set; }

        public int CancelledPreflights { get; private set; }

        public TaskCompletionSource PreflightStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WebsockifyTokenStore Tokens { get; } = new();

        public RecordingForwarder Forwarder { get; } = new();

        public VncConsoleService CreateService()
        {
            VirshClient virsh = new(Options.Create(new LibvirtOptions { Uri = "test:///websockify-regression" }), RunAsync);
            return new VncConsoleService(
                Options.Create(new VncOptions { MaximumSessions = 1 }),
                virsh,
                Forwarder,
                Options.Create(new RpcOptions { Token = _rpcToken }),
                daemon: new FakeDaemon(),
                tokenStore: Tokens);
        }

        private async Task<string> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert(executable == "virsh" && arguments[0] == "--connect" && arguments[1] == "test:///websockify-regression", "VNC fixtures must use only the injected virsh runner.");
            string[] command = arguments.Skip(2).ToArray();
            Commands.Add(command);
            if (BlockPreflight && command[0] == "dominfo" && command[1] == _uuid && cancellationToken.CanBeCanceled && !PreflightStarted.Task.IsCompleted)
            {
                PreflightStarted.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    CancelledPreflights++;
                    throw;
                }
            }

            string uuid = ReturnReplacementIdentity ? _replacementUuid : _uuid;
            return command[0] switch
            {
                "dominfo" => $"""
                    Name: vm
                    UUID: {uuid}
                    Id: 3
                    State: running
                    CPU(s): 2
                    Max memory: 1048576 KiB
                    Used memory: 1048576 KiB
                    Persistent: yes
                    """,
                "dumpxml" => $"<domain><name>vm</name><uuid>{uuid}</uuid><metadata><managed xmlns='urn:kvmcontrol:managed' version='1'>{uuid}</managed></metadata><devices /></domain>",
                "vncdisplay" => ":27",
                "qemu-monitor-command" => string.Empty,
                _ => throw new InvalidOperationException("Unexpected VNC fixture command: " + command[0]),
            };
        }
    }

    private sealed class RecordingForwarder : IHttpForwarder
    {
        public int Calls { get; private set; }

        public ValueTask<ForwarderError> SendAsync(HttpContext context, string destinationPrefix, HttpMessageInvoker httpClient, ForwarderRequestConfig requestConfig, HttpTransformer transformer)
        {
            throw new InvalidOperationException("The Cluster proxy must pass its cancellation token to YARP.");
        }

        public ValueTask<ForwarderError> SendAsync(HttpContext context, string destinationPrefix, HttpMessageInvoker httpClient, ForwarderRequestConfig requestConfig, HttpTransformer transformer, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(ForwarderError.None);
        }
    }

    private sealed class FakeDaemon : IWebsockifyDaemon
    {
        public Task<WebsockifyEndpoint> GetEndpointAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new WebsockifyEndpoint(6081, CancellationToken.None));
        }
    }

    private sealed class WebSocketFeature : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest => true;

        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            throw new InvalidOperationException("The Cluster gateway must let YARP own the WebSocket upgrade.");
        }
    }
}

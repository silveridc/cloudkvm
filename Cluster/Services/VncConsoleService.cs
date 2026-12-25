using Cluster.Interface;
using Cluster.Models.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Yarp.ReverseProxy.Forwarder;

namespace Cluster.Services;

// Pending and active sessions both retain their per-VM reservation and node-wide slot.
public sealed class VncConsoleService(
    IOptions<VncOptions> options,
    IVirshClient virshClient,
    IHttpForwarder? forwarder = null,
    IOptions<RpcOptions>? rpcOptions = null,
    IHostApplicationLifetime? lifetime = null,
    IWebsockifyDaemon? daemon = null,
    WebsockifyTokenStore? tokenStore = null,
    ILogger<VncConsoleService>? logger = null) : IVncConsoleService
{
    private static readonly ForwarderRequestConfig _forwarderConfig = new()
    {
        Version = HttpVersion.Version11,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        ActivityTimeout = TimeSpan.FromHours(1),
    };

    private readonly ConcurrentDictionary<string, VncConsoleSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _virtualMachineSessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sessionSlots = new(Math.Clamp(options.Value.MaximumSessions, 1, 256));
    private readonly ILogger<VncConsoleService> _logger = logger ?? NullLogger<VncConsoleService>.Instance;

    public async Task<VncConsoleOpenResult> OpenAsync(string name, CancellationToken cancellationToken)
    {
        using CancellationTokenSource opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime?.ApplicationStopping ?? CancellationToken.None);
        CancellationToken token = opening.Token;
        VirshVirtualMachine? virtualMachine = await virshClient.GetVirtualMachineAsync(name, token);
        if (virtualMachine is null)
        {
            throw new InvalidOperationException("Virtual machine was not found or is not managed by KvmControl.");
        }

        if (virtualMachine.ConfigOnly)
        {
            throw new InvalidOperationException("Configuration-only virtual machines do not allow console access.");
        }

        if (virtualMachine.State != VirshVirtualMachineState.Running)
        {
            throw new InvalidOperationException("Virtual machine must be running before opening a VNC console.");
        }

        if (!await _sessionSlots.WaitAsync(0, token))
        {
            throw new InvalidOperationException("The VNC session limit has been reached.");
        }

        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string virtualMachineName = virtualMachine.Name;
        if (!_virtualMachineSessions.TryAdd(virtualMachineName, id))
        {
            _sessionSlots.Release();
            throw new InvalidOperationException("A VNC console session already exists for this virtual machine.");
        }

        bool passwordAttempted = false;
        bool sessionCommitted = false;
        try
        {
            TimeSpan duration = TimeSpan.FromSeconds(Math.Clamp(options.Value.SessionLifetimeSeconds, 30, 1800));
            DateTimeOffset expiresAt = DateTimeOffset.UtcNow.Add(duration);
            string password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(6));
            passwordAttempted = true;
            await virshClient.SetVncPasswordAsync(virtualMachine.Uuid, password, duration, token);
            int vncPort = await virshClient.GetVncPortAsync(virtualMachine.Uuid, token);
            token.ThrowIfCancellationRequested();
            if (vncPort is < 1 or > 65535 || expiresAt <= DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException("The VNC console session could not be opened.");
            }

            VncConsoleSession session = new(id, virtualMachineName, virtualMachine.Uuid, expiresAt, vncPort);
            if (!_sessions.TryAdd(id, session))
            {
                throw new InvalidOperationException("Unable to register the VNC console session.");
            }

            sessionCommitted = true;
            return new VncConsoleOpenResult(id, password);
        }
        finally
        {
            if (!sessionCommitted)
            {
                if (passwordAttempted)
                {
                    await ExpirePasswordSafelyAsync(virtualMachine.Uuid);
                }

                if (_virtualMachineSessions.TryRemove(new KeyValuePair<string, string>(virtualMachineName, id)))
                {
                    _sessionSlots.Release();
                }
            }
        }
    }

    public async Task ProxyAsync(HttpContext context)
    {
        if (!context.Request.IsHttps || context.Request.QueryString.HasValue || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        StringValues authorization = context.Request.Headers.Authorization;
        if (authorization.Count != 1 || !ClusterRpcAuthentication.IsAuthorized(rpcOptions?.Value.Token ?? string.Empty, authorization[0]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        StringValues sessionHeaders = context.Request.Headers["x-kvm-console-session"];
        if (sessionHeaders.Count != 1 || !WebsockifyTokenStore.IsSessionId(sessionHeaders[0]))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string sessionId = sessionHeaders[0]!;
        if (!_sessions.TryRemove(sessionId, out VncConsoleSession? session))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        try
        {
            TimeSpan remaining = session.ExpiresAt - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            VirshVirtualMachine? currentVirtualMachine = await virshClient.GetVirtualMachineAsync(session.VirtualMachineUuid, context.RequestAborted);
            if (currentVirtualMachine is null || currentVirtualMachine.ConfigOnly
                || currentVirtualMachine.State != VirshVirtualMachineState.Running
                || !string.Equals(currentVirtualMachine.Uuid, session.VirtualMachineUuid, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            int currentVncPort = await virshClient.GetVncPortAsync(session.VirtualMachineUuid, context.RequestAborted);
            if (currentVncPort != session.VncPort)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            using CancellationTokenSource proxy = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime?.ApplicationStopping ?? CancellationToken.None);
            proxy.CancelAfter(remaining);
            using CancellationTokenRegistration abort = proxy.Token.Register(context.Abort);
            try
            {
                if (daemon is null || forwarder is null || tokenStore is null)
                {
                    throw new InvalidOperationException("The VNC WebSocket gateway is not configured.");
                }

                WebsockifyEndpoint endpoint = await daemon.GetEndpointAsync(proxy.Token);
                using CancellationTokenRegistration daemonExit = endpoint.Exited.Register(proxy.Cancel);
                tokenStore.Register(session, proxy.Token);
                using HttpMessageInvoker client = CreateClient(endpoint.Port);
                ForwarderError error = await forwarder.SendAsync(context, "http://localhost/", client, _forwarderConfig, new VncConsoleTransformer(sessionId), proxy.Token);
                if (error != ForwarderError.None && !proxy.IsCancellationRequested)
                {
                    _logger.LogWarning("VNC WebSocket forwarding failed ({Category}).", error);
                    FailProxy(context);
                }
            }
            catch (Exception) when (proxy.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (Exception exception)
            {
                _logger.LogWarning("VNC WebSocket gateway failed ({Category}).", exception.GetType().Name);
                FailProxy(context);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning("VNC session verification failed ({Category}).", exception.GetType().Name);
            FailProxy(context);
        }
        finally
        {
            tokenStore?.Remove(sessionId);
            await DisposeSessionAsync(session);
        }
    }

    public async Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken)
    {
        bool stopping = lifetime?.ApplicationStopping.IsCancellationRequested == true;
        foreach ((string id, VncConsoleSession session) in _sessions)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if ((stopping || session.ExpiresAt <= DateTimeOffset.UtcNow) && _sessions.TryRemove(id, out VncConsoleSession? expiredSession))
            {
                await DisposeSessionAsync(expiredSession);
            }
        }
    }

    private static HttpMessageInvoker CreateClient(int port)
    {
        SocketsHttpHandler handler = new()
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ActivityHeadersPropagator = null,
            ConnectCallback = async (_, cancellationToken) =>
            {
                Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpMessageInvoker(handler, disposeHandler: true);
    }

    private static void FailProxy(HttpContext context)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
        }
        else
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
    }

    private async Task DisposeSessionAsync(VncConsoleSession session)
    {
        try
        {
            await ExpirePasswordSafelyAsync(session.VirtualMachineUuid);
        }
        finally
        {
            if (_virtualMachineSessions.TryRemove(new KeyValuePair<string, string>(session.VirtualMachineName, session.Id)))
            {
                _sessionSlots.Release();
            }
        }
    }

    private async Task ExpirePasswordSafelyAsync(string expectedUuid)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            VirshVirtualMachine? currentVirtualMachine = await virshClient.GetVirtualMachineAsync(expectedUuid, timeout.Token);
            if (currentVirtualMachine is null
                || !string.Equals(currentVirtualMachine.Uuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await virshClient.ExpireVncPasswordAsync(expectedUuid, timeout.Token);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("VNC password cleanup failed ({Category}).", exception.GetType().Name);
        }
    }
}

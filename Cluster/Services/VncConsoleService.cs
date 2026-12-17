using Cluster.Interface;
using Google.Protobuf;
using Grpc.Core;
using Kvm.Protos;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Cluster.Services;

// One session per managed guest, with a node-wide session limit.
public sealed class VncConsoleService(IOptions<Models.Options.VncOptions> options, IVirshClient virshClient) : IVncConsoleService
{
    private const int _maximumFrameBytes = 1024 * 1024;
    private readonly ConcurrentDictionary<string, VncConsoleSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _virtualMachineSessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sessionSlots = new(Math.Clamp(options.Value.MaximumSessions, 1, 256));

    // Only running managed guests can reserve a slot and receive an eight-character temporary password.
    public async Task<VncConsoleOpenResult> OpenAsync(string name, CancellationToken cancellationToken)
    {
        VirshVirtualMachine? virtualMachine = await virshClient.GetVirtualMachineAsync(name, cancellationToken);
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

        if (!await _sessionSlots.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("The VNC session limit has been reached.");
        }

        string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        if (!_virtualMachineSessions.TryAdd(name, id))
        {
            _sessionSlots.Release();
            throw new InvalidOperationException("A VNC console session already exists for this virtual machine.");
        }

        bool passwordSet = false;
        bool sessionCommitted = false;
        try
        {
            TimeSpan lifetime = TimeSpan.FromSeconds(Math.Clamp(options.Value.SessionLifetimeSeconds, 30, 1800));
            string password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(6));
            await virshClient.SetVncPasswordAsync(name, password, lifetime, cancellationToken);
            passwordSet = true;
            int vncPort = await virshClient.GetVncPortAsync(name, cancellationToken);

            VncConsoleSession session = new(id, name, DateTimeOffset.UtcNow.Add(lifetime), vncPort);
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
                if (passwordSet)
                {
                    await ExpirePasswordSafelyAsync(name);
                }

                _virtualMachineSessions.TryRemove(new KeyValuePair<string, string>(name, id));
                _sessionSlots.Release();
            }
        }
    }

    // The first frame carries only the session ID, consumed exactly once.
    // Forward only to loopback; either stream ending, cancellation or expiry ends the proxy.
    public async Task ProxyAsync(IAsyncStreamReader<VncProxyFrame> requestStream, IServerStreamWriter<VncProxyFrame> responseStream, CancellationToken cancellationToken)
    {
        if (!await requestStream.MoveNext(cancellationToken) || string.IsNullOrWhiteSpace(requestStream.Current.SessionId) || requestStream.Current.Data.Length != 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The first VNC proxy frame must identify a session and contain no data."));
        }

        string sessionId = requestStream.Current.SessionId;
        if (!_sessions.TryRemove(sessionId, out VncConsoleSession? session))
        {
            throw new RpcException(new Status(StatusCode.NotFound, "VNC console session was not found."));
        }

        if (session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            DisposeSession(session);
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "VNC console session has expired."));
        }

        using TcpClient tcpClient = new();
        using CancellationTokenSource proxyCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        proxyCancellation.CancelAfter(session.ExpiresAt - DateTimeOffset.UtcNow);
        try
        {
            await tcpClient.ConnectAsync(IPAddress.Loopback, session.VncPort, proxyCancellation.Token);
            using NetworkStream vncStream = tcpClient.GetStream();
            Task requestTask = CopyRequestsAsync(requestStream, vncStream, proxyCancellation.Token);
            Task responseTask = CopyResponsesAsync(sessionId, vncStream, responseStream, proxyCancellation.Token);
            await Task.WhenAny(requestTask, responseTask);
            proxyCancellation.Cancel();
            await IgnoreCancellationAsync(requestTask);
            await IgnoreCancellationAsync(responseTask);
        }
        finally
        {
            DisposeSession(session);
        }
    }

    // Expired, unclaimed sessions lose their passwords and release their slots.
    public async Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken)
    {
        foreach ((string id, VncConsoleSession session) in _sessions)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (session.ExpiresAt <= DateTimeOffset.UtcNow && _sessions.TryRemove(id, out VncConsoleSession? expiredSession))
            {
                await DisposeSessionAsync(expiredSession);
            }
        }
    }

    // Subsequent request frames contain only nonempty data, at most 1 MiB.
    private static async Task CopyRequestsAsync(IAsyncStreamReader<VncProxyFrame> requestStream, NetworkStream vncStream, CancellationToken cancellationToken)
    {
        while (await requestStream.MoveNext(cancellationToken))
        {
            VncProxyFrame frame = requestStream.Current;
            if (!string.IsNullOrEmpty(frame.SessionId) || frame.Data.IsEmpty || frame.Data.Length > _maximumFrameBytes)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "VNC data frames are invalid or too large."));
            }

            await vncStream.WriteAsync(frame.Data.Memory, cancellationToken);
        }
    }

    private static async Task CopyResponsesAsync(string sessionId, NetworkStream vncStream, IServerStreamWriter<VncProxyFrame> responseStream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[32 * 1024];
        while (!cancellationToken.IsCancellationRequested)
        {
            int bytesRead = await vncStream.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
            {
                return;
            }

            await responseStream.WriteAsync(new VncProxyFrame { SessionId = sessionId, Data = ByteString.CopyFrom(buffer, 0, bytesRead) }, cancellationToken);
        }
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void DisposeSession(VncConsoleSession session)
    {
        ExpirePasswordSafelyAsync(session.VirtualMachineName).GetAwaiter().GetResult();
        ReleaseSessionSlot(session);
    }

    private async Task DisposeSessionAsync(VncConsoleSession session)
    {
        await ExpirePasswordSafelyAsync(session.VirtualMachineName);
        ReleaseSessionSlot(session);
    }

    private void ReleaseSessionSlot(VncConsoleSession session)
    {
        if (_virtualMachineSessions.TryRemove(new KeyValuePair<string, string>(session.VirtualMachineName, session.Id)))
        {
            _sessionSlots.Release();
        }
    }

    private async Task ExpirePasswordSafelyAsync(string name)
    {
        try
        {
            await virshClient.ExpireVncPasswordAsync(name, CancellationToken.None);
        }
        catch
        {
        }
    }
}

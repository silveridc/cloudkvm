using Control.Interface;
using Control.Resources;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Kvm.Protos;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Control.Services;

// Resolve at call time so queued work uses current credentials and node policy. Retired channels drain active calls.
public sealed class ClusterClientFactory(INodeRegistry registry) : IClusterClientFactory, IDisposable
{
    private readonly object _syncRoot = new();
    private readonly Dictionary<string, ConnectionEntry> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ConnectionEntry> _retired = [];
    private bool _disposed;

    public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? client)
    {
        if (!registry.TryGetNode(node, out NodeConnection? connection) || connection is null || string.IsNullOrWhiteSpace(connection.RpcToken))
        {
            client = null;
            return false;
        }

        client = new ClusterAgent.ClusterAgentClient(new NodeCallInvoker(this, node));
        return true;
    }

    public bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? client)
    {
        if (string.IsNullOrWhiteSpace(expectedNodeId) || !registry.TryGetNode(node, out NodeConnection? connection)
            || connection is null || connection.Id != expectedNodeId || string.IsNullOrWhiteSpace(connection.RpcToken)
            || (expectedAgentId is not null && connection.AgentId != expectedAgentId))
        {
            client = null;
            return false;
        }

        client = new ClusterAgent.ClusterAgentClient(new NodeCallInvoker(this, node, expectedNodeId, expectedAgentId));
        return true;
    }

    public static SocketsHttpHandler CreateHttpHandler(bool allowSelfSignedCertificate)
    {
        SocketsHttpHandler handler = new();
        if (allowSelfSignedCertificate)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                certificate is X509Certificate2
                && (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) == 0;
        }

        return handler;
    }

    private CallLease Acquire(string node, string method, string? expectedNodeId = null, string? expectedAgentId = null)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!registry.TryGetNode(node, out NodeConnection? connection) || connection is null || string.IsNullOrWhiteSpace(connection.RpcToken))
            {
                throw new RpcException(new Status(StatusCode.Unavailable, "The node is disabled or unavailable."));
            }

            if ((expectedNodeId is not null && connection.Id != expectedNodeId)
                || (expectedAgentId is not null && connection.AgentId != expectedAgentId))
            {
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "The node directory or agent identity changed."));
            }

            if (connection.Maintenance && !IsReadOnly(method))
            {
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "The node is in maintenance mode."));
            }

            string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{connection.Address}\n{connection.RpcToken}\n{connection.AllowSelfSignedCertificate}")));
            if (!_connections.TryGetValue(node, out ConnectionEntry? entry) || entry.Fingerprint != fingerprint)
            {
                SocketsHttpHandler handler = CreateHttpHandler(connection.AllowSelfSignedCertificate);
                GrpcChannel channel = GrpcChannel.ForAddress(connection.Address, new GrpcChannelOptions { HttpHandler = new RpcPathHandler(handler) });
                ConnectionEntry replacement = new(fingerprint, channel, channel.Intercept(new ClusterAuthenticationInterceptor(connection.RpcToken)));
                if (entry is not null)
                {
                    entry.Retired = true;
                    if (entry.ActiveCalls == 0)
                    {
                        entry.Channel.Dispose();
                    }
                    else
                    {
                        _retired.Add(entry);
                    }
                }

                _connections[node] = replacement;
                entry = replacement;
            }

            entry.ActiveCalls++;
            return new CallLease(entry.Invoker, () => Release(entry));
        }
    }

    private void Release(ConnectionEntry entry)
    {
        lock (_syncRoot)
        {
            entry.ActiveCalls--;
            if (entry.Retired && entry.ActiveCalls == 0)
            {
                _retired.Remove(entry);
                entry.Channel.Dispose();
            }
        }
    }

    private static bool IsReadOnly(string method)
    {
        return method is "GetHostStatus" or "ListVirtualMachines" or "GetVirtualMachine" or "GetVirtualMachineNetwork" or "GetVirtualMachineConfig" or "ListNetworks" or "ListNatRules" or "GetNodeMetrics" or "GetNodeInventory" or "ListAdoptionCandidates" or "GetVirtualMachineAdoptionPreview" or "GetAgentCapabilities" or "GetProvisioningReceipt" or "GetProvisioningEvidence" or "GetImageTransferReceipt" or "InspectImagePath" or "VerifyImageReplica" or "GetVmPolicy" or "GetVirtualMachineResourceLimits" or "GetHostDiagnostics";
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (ConnectionEntry entry in _connections.Values.Concat(_retired))
            {
                entry.Channel.Dispose();
            }

            _connections.Clear();
            _retired.Clear();
        }
    }

    private sealed class ConnectionEntry(string fingerprint, GrpcChannel channel, CallInvoker invoker)
    {
        public string Fingerprint { get; } = fingerprint;

        public GrpcChannel Channel { get; } = channel;

        public CallInvoker Invoker { get; } = invoker;

        public int ActiveCalls { get; set; }

        public bool Retired { get; set; }
    }

    private sealed class CallLease(CallInvoker invoker, Action release) : IDisposable
    {
        private int _released;

        public CallInvoker Invoker { get; } = invoker;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                release();
            }
        }
    }

    private sealed class NodeCallInvoker(ClusterClientFactory factory, string node, string? expectedNodeId = null, string? expectedAgentId = null) : CallInvoker
    {
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            using CallLease lease = factory.Acquire(node, method.Name, expectedNodeId, expectedAgentId);
            return lease.Invoker.BlockingUnaryCall(method, host, options, request);
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            CallLease lease = factory.Acquire(node, method.Name, expectedNodeId, expectedAgentId);
            try
            {
                AsyncUnaryCall<TResponse> call = lease.Invoker.AsyncUnaryCall(method, host, options, request);
                return new AsyncUnaryCall<TResponse>(CompleteAsync(call.ResponseAsync, lease), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, () => DisposeCall(call, lease));
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            CallLease lease = factory.Acquire(node, method.Name, expectedNodeId, expectedAgentId);
            try
            {
                AsyncServerStreamingCall<TResponse> call = lease.Invoker.AsyncServerStreamingCall(method, host, options, request);
                return new AsyncServerStreamingCall<TResponse>(new LeasedReader<TResponse>(call.ResponseStream, lease), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, () => DisposeCall(call, lease));
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            CallLease lease = factory.Acquire(node, method.Name, expectedNodeId, expectedAgentId);
            try
            {
                AsyncClientStreamingCall<TRequest, TResponse> call = lease.Invoker.AsyncClientStreamingCall(method, host, options);
                return new AsyncClientStreamingCall<TRequest, TResponse>(call.RequestStream, CompleteAsync(call.ResponseAsync, lease), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, () => DisposeCall(call, lease));
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            CallLease lease = factory.Acquire(node, method.Name, expectedNodeId, expectedAgentId);
            try
            {
                AsyncDuplexStreamingCall<TRequest, TResponse> call = lease.Invoker.AsyncDuplexStreamingCall(method, host, options);
                return new AsyncDuplexStreamingCall<TRequest, TResponse>(call.RequestStream, new LeasedReader<TResponse>(call.ResponseStream, lease), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, () => DisposeCall(call, lease));
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        private static async Task<T> CompleteAsync<T>(Task<T> response, CallLease lease)
        {
            try
            {
                return await response;
            }
            finally
            {
                lease.Dispose();
            }
        }

        private static void DisposeCall(IDisposable call, CallLease lease)
        {
            try
            {
                call.Dispose();
            }
            finally
            {
                lease.Dispose();
            }
        }
    }

    private sealed class LeasedReader<T>(IAsyncStreamReader<T> reader, CallLease lease) : IAsyncStreamReader<T>
    {
        public T Current => reader.Current;

        public async Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            try
            {
                bool next = await reader.MoveNext(cancellationToken);
                if (!next)
                {
                    lease.Dispose();
                }

                return next;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }
    }
}

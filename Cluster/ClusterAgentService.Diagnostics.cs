using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<HostDiagnosticsReply> GetHostDiagnostics(HostDiagnosticsRequest request, ServerCallContext context)
    {
        if (hostDiagnostics is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Host diagnostics are unavailable."));
        }

        try
        {
            return await hostDiagnostics.ReadAsync(request.HasMinutes ? request.Minutes : null, request.HasLines ? request.Lines : null, context.CancellationToken);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Diagnostics limits are invalid."));
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Host diagnostics timed out."));
        }
    }
}

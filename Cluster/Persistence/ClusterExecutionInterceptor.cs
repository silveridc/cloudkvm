using Grpc.Core;
using Grpc.Core.Interceptors;
using Kvm.Protos;
using System.Text.RegularExpressions;

namespace Cluster.Persistence;

// Only method, resource identity, correlation and status are journaled; requests and replies may contain secrets.
public sealed class ClusterExecutionInterceptor(ClusterDatabase database, ILogger<ClusterExecutionInterceptor> logger) : Interceptor
{
    private static readonly Regex _identifierPattern = new("\\A[A-Za-z0-9_.-]{1,128}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
        where TRequest : class
        where TResponse : class
    {
        string? resource = GetResource(request);
        if (resource is null)
        {
            return await continuation(request, context);
        }

        string? suppliedCorrelation = context.RequestHeaders.GetValue("x-kvmcontrol-request-id");
        string correlation = IsSafeIdentifier(suppliedCorrelation) ? suppliedCorrelation! : Guid.NewGuid().ToString("N");
        long executionId;
        try
        {
            executionId = await database.StartExecutionAsync(context.Method, resource, correlation, context.CancellationToken);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogError("Unable to record the start of cluster RPC {Method}; host mutation was not started.", context.Method);
            throw new RpcException(new Status(StatusCode.Unavailable, "The cluster execution journal is unavailable."));
        }

        string status = "Failed";
        try
        {
            TResponse response = await continuation(request, context);
            status = context.Status.StatusCode.ToString();
            return response;
        }
        catch (RpcException exception)
        {
            status = exception.StatusCode.ToString();
            throw;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            status = StatusCode.Cancelled.ToString();
            throw;
        }
        finally
        {
            try
            {
                // Terminal recording is bounded and independent of the caller's cancellation.
                using CancellationTokenSource completionTimeout = new(TimeSpan.FromSeconds(5));
                await database.CompleteExecutionAsync(executionId, status, completionTimeout.Token);
            }
            catch (Exception)
            {
                // Preserve the actual RPC result; a retryable failure could repeat a successful host mutation.
                logger.LogCritical("Unable to record terminal status {Status} for cluster execution {ExecutionId}; its persisted outcome remains unknown.", status, executionId);
            }
        }
    }

    private static string? GetResource<TRequest>(TRequest request)
        where TRequest : class
    {
        string? resource = request switch
        {
            CreateVirtualMachineRequest mutation => mutation.Name,
            AdoptVirtualMachineRequest mutation => mutation.Name,
            DeleteVirtualMachineRequest mutation => mutation.Name,
            ChangePowerStateRequest mutation => mutation.Name,
            UpdateVirtualMachineConfigRequest mutation => mutation.Name,
            ResizeVirtualMachineDiskRequest mutation => mutation.Name,
            CreateBridgeRequest mutation => mutation.Name,
            DeleteBridgeRequest mutation => mutation.Name,
            CreateNatRuleRequest => "nat",
            DeleteNatRuleRequest mutation => mutation.Id,
            OpenVncConsoleRequest mutation => mutation.Name,
            UpdateVmPolicyRequest mutation => mutation.Name,
            UpdateVirtualMachineResourceLimitsRequest mutation => mutation.Name,
            BatchVmPowerRequest => "vm-batch",
            HostDiagnosticsRequest => "host-diagnostics",
            _ => null,
        };
        if (resource is null)
        {
            return null;
        }

        return IsSafeIdentifier(resource) ? resource : "invalid";
    }

    private static bool IsSafeIdentifier(string? value)
    {
        return value is { Length: > 0 and <= 128 } && _identifierPattern.IsMatch(value);
    }
}

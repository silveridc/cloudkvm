namespace Cluster.Services;

public interface IVmOperationsCommands
{
    Task<bool> IsNativeAutostartEnabledAsync(string uuid, CancellationToken cancellationToken);

    Task DefinePolicyAsync(string xml, CancellationToken cancellationToken);
}

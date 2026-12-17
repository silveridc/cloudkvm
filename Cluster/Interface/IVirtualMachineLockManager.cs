namespace Cluster.Interface;

// Process-local locks use name-hashed slots; colliding names also serialize.
public interface IVirtualMachineLockManager
{
    // Cancellation applies while waiting and is passed to the action.
    Task<T> RunAsync<T>(string name, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);

    Task RunAsync(string name, Func<CancellationToken, Task> action, CancellationToken cancellationToken);
}

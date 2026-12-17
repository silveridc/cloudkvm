using Cluster.Services;

namespace Cluster.Interface;

public interface IVirtualMachineProvisioner
{
    // Creates a managed domain with its own OVMF variables, qcow2 disk and cloud-init image.
    // Failures roll back the domain and storage before propagating.
    Task<VirshVirtualMachine> CreateAsync(VirtualMachineProvisionRequest request, CancellationToken cancellationToken);

    // Requires a managed domain; running guests require force.
    // deleteStorage also removes the managed storage directory.
    Task DeleteAsync(string name, bool force, bool deleteStorage, CancellationToken cancellationToken);

    // For untracked/preexisting domains only; implementations must compare UUID under the name lock.
    Task DeleteIfUuidMatchesAsync(string name, string expectedUuid, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("UUID-protected virtual machine deletion is unavailable.");
    }
}

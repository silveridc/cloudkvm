using Control.Ipam;
using Control.Resources;
using Control.Security;
using Grpc.Core;

namespace Control.Services;

public sealed class ProvisioningService(IpamStore ipam, VmCreationCoordinator coordinator, AccessStore access)
{
    public async Task<AdminServiceResult<IpamCreationIntent>> GetAsync(string node, string id, AdminActor actor, CancellationToken cancellationToken)
    {
        try
        {
            return AdminServiceResult<IpamCreationIntent>.Ok(await VisibleIntentAsync(node, id, actor, cancellationToken));
        }
        catch (ResourceException exception)
        {
            return AdminServiceResult<IpamCreationIntent>.ResourceError(exception);
        }
    }

    public async Task<AdminServiceResult<IpamCreationIntent>> ReconcileAsync(string node, string id, AdminActor actor, CancellationToken cancellationToken)
    {
        try
        {
            await VisibleIntentAsync(node, id, actor, cancellationToken);
            return AdminServiceResult<IpamCreationIntent>.Ok(await coordinator.ReconcileAsync(id, actor, cancellationToken));
        }
        catch (ResourceException exception)
        {
            return AdminServiceResult<IpamCreationIntent>.ResourceError(exception);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<IpamCreationIntent>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<IpamCreationIntent>> TerminateAsync(string node, string id, AdminActor actor, CancellationToken cancellationToken)
    {
        try
        {
            IpamCreationIntent? intent = await ipam.GetIntentAsync(id, cancellationToken);
            if (intent is null || !intent.NodeName.Equals(node, StringComparison.OrdinalIgnoreCase))
            {
                return AdminServiceResult<IpamCreationIntent>.NotFound();
            }

            return AdminServiceResult<IpamCreationIntent>.Ok(await coordinator.TerminateAsync(id, actor, cancellationToken));
        }
        catch (ResourceException exception)
        {
            return AdminServiceResult<IpamCreationIntent>.ResourceError(exception);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<IpamCreationIntent>.ClusterError(exception);
        }
    }

    private async Task<IpamCreationIntent> VisibleIntentAsync(string node, string id, AdminActor actor, CancellationToken cancellationToken)
    {
        AdminActor current = await access.GetActorAsync(actor.Id, cancellationToken)
            ?? throw new ResourceException("Permission denied.", StatusCodes.Status403Forbidden);
        IpamCreationIntent intent = await ipam.GetIntentAsync(id, current, cancellationToken);
        if (!intent.NodeName.Equals(node, StringComparison.OrdinalIgnoreCase))
        {
            throw new ResourceException("Creation intent not found.", StatusCodes.Status404NotFound);
        }

        if (!current.CanImage("images.read", intent.ImageVersionId, intent.NodeName)
            || (intent.UnmanagedAddress is not null && !current.IsSuperAdministrator))
        {
            throw new ResourceException("Permission denied.", StatusCodes.Status403Forbidden);
        }

        return intent;
    }
}

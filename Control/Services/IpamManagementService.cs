using Control.Ipam;
using Control.Security;

namespace Control.Services;

public sealed class IpamManagementService(IpamStore store)
{
    public async Task<AdminServiceResult<IpamPage<IpamPool>>> ListPoolsAsync(AdminActor actor, string? node, string? after, int limit, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamPage<IpamPool>>.Ok(await store.PoolsAsync(actor, node, after, limit, cancellationToken));
    }

    public async Task<AdminServiceResult<IpamPool>> GetPoolAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamPool>.Ok(await store.PoolAsync(id, actor, cancellationToken));
    }

    public async Task<AdminServiceResult<IpamPool>> CreatePoolAsync(IpamPoolInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        IpamPool pool = await store.SavePoolAsync(null, input, actor, correlation, cancellationToken);
        return AdminServiceResult<IpamPool>.Ok(pool, $"/ipam/pools/{Uri.EscapeDataString(pool.Id)}");
    }

    public async Task<AdminServiceResult<IpamPool>> UpdatePoolAsync(string id, IpamPoolInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamPool>.Ok(await store.SavePoolAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeletePoolAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeletePoolAsync(id, revision, actor, correlation, cancellationToken);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IpamPage<IpamAddress>>> ListAddressesAsync(string id, AdminActor actor, string? after, int limit, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamPage<IpamAddress>>.Ok(await store.AddressesAsync(id, actor, after, limit, cancellationToken));
    }

    public async Task<AdminServiceResult<IReadOnlyList<IpamAddress>>> RegisterAddressesAsync(string id, IpamAddressRegistration input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<IpamAddress>>.Ok(await store.RegisterAddressesAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteAddressAsync(string id, string addressId, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeleteAddressAsync(id, addressId, revision, actor, correlation, cancellationToken);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IpamPage<IpamBinding>>> ListBindingsAsync(string id, AdminActor actor, string? after, int limit, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamPage<IpamBinding>>.Ok(await store.BindingsAsync(id, actor, after, limit, cancellationToken));
    }

    public async Task<AdminServiceResult<IpamBinding>> GetBindingAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IpamBinding>.Ok(await store.BindingAsync(id, actor, cancellationToken));
    }
}

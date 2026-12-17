using Control.Resources;
using Control.Security;

namespace Control.Services;

public sealed class ResourceDirectoryService(
    ResourceStore store,
    NodeRegistry registry,
    NodeConnectionCheck checker,
    ILogger<ResourceDirectoryService> logger)
{
    public async Task<AdminServiceResult<IReadOnlyList<RegionResource>>> ListRegionsAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        IReadOnlyList<RegionResource> regions = await store.RegionsAsync(cancellationToken);
        if (!actor.AllNodes)
        {
            IReadOnlyList<NodeResource> nodes = await VisibleNodesAsync(actor, cancellationToken);
            HashSet<string?> ids = nodes.Select(node => node.RegionId).ToHashSet();
            regions = regions.Where(region => ids.Contains(region.Id)).ToArray();
        }

        return AdminServiceResult<IReadOnlyList<RegionResource>>.Ok(regions);
    }

    public async Task<AdminServiceResult<RegionResource>> GetRegionAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        RegionResource? region = await store.GetRegionAsync(id, cancellationToken);
        if (region is null)
        {
            return AdminServiceResult<RegionResource>.NotFound();
        }

        if (!actor.AllNodes)
        {
            IReadOnlyList<NodeResource> nodes = await VisibleNodesAsync(actor, cancellationToken);
            if (!nodes.Any(node => node.RegionId == region.Id))
            {
                return AdminServiceResult<RegionResource>.NotFound();
            }
        }

        return AdminServiceResult<RegionResource>.Ok(region);
    }

    public async Task<AdminServiceResult<RegionResource>> CreateRegionAsync(RegionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        RegionResource created = await store.SaveRegionAsync(null, input, actor, correlation, cancellationToken);
        return AdminServiceResult<RegionResource>.Ok(created, $"/resources/regions/{Uri.EscapeDataString(created.Id)}");
    }

    public async Task<AdminServiceResult<RegionResource>> UpdateRegionAsync(string id, RegionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<RegionResource>.Ok(await store.SaveRegionAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteRegionAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeleteAsync("regions", id, revision, actor, correlation, cancellationToken);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<NodeGroupResource>>> ListNodeGroupsAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        IReadOnlyList<NodeGroupResource> groups = await store.GroupsAsync(cancellationToken);
        if (!actor.AllNodes)
        {
            IReadOnlyList<NodeResource> nodes = await VisibleNodesAsync(actor, cancellationToken);
            HashSet<string?> ids = nodes.Select(node => node.GroupId).ToHashSet();
            groups = groups.Where(group => ids.Contains(group.Id)).ToArray();
        }

        return AdminServiceResult<IReadOnlyList<NodeGroupResource>>.Ok(groups);
    }

    public async Task<AdminServiceResult<NodeGroupResource>> GetNodeGroupAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        NodeGroupResource? group = await store.GetGroupAsync(id, cancellationToken);
        if (group is null)
        {
            return AdminServiceResult<NodeGroupResource>.NotFound();
        }

        if (!actor.AllNodes)
        {
            IReadOnlyList<NodeResource> nodes = await VisibleNodesAsync(actor, cancellationToken);
            if (!nodes.Any(node => node.GroupId == group.Id))
            {
                return AdminServiceResult<NodeGroupResource>.NotFound();
            }
        }

        return AdminServiceResult<NodeGroupResource>.Ok(group);
    }

    public async Task<AdminServiceResult<NodeGroupResource>> CreateNodeGroupAsync(NodeGroupInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        NodeGroupResource created = await store.SaveGroupAsync(null, input, actor, correlation, cancellationToken);
        return AdminServiceResult<NodeGroupResource>.Ok(created, $"/resources/nodegroups/{Uri.EscapeDataString(created.Id)}");
    }

    public async Task<AdminServiceResult<NodeGroupResource>> UpdateNodeGroupAsync(string id, NodeGroupInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<NodeGroupResource>.Ok(await store.SaveGroupAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteNodeGroupAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeleteAsync("node-groups", id, revision, actor, correlation, cancellationToken);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<NodeResource>>> ListNodesAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<NodeResource>>.Ok(await VisibleNodesAsync(actor, cancellationToken));
    }

    public async Task<AdminServiceResult<NodeResource>> GetNodeAsync(string id, AdminActor actor, CancellationToken cancellationToken)
    {
        NodeResource? node = await store.GetNodeAsync(id, cancellationToken);
        if (node is null || !actor.Can("nodes.read", node.Name))
        {
            return AdminServiceResult<NodeResource>.NotFound();
        }

        return AdminServiceResult<NodeResource>.Ok(node);
    }

    public async Task<AdminServiceResult<NodeResource>> CreateNodeAsync(NodeInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        NodeResource node = await store.SaveNodeAsync(null, input, actor, correlation, cancellationToken);
        await RefreshDirectoryAsync();
        return AdminServiceResult<NodeResource>.Ok(node, $"/resources/nodes/{Uri.EscapeDataString(node.Id)}");
    }

    public async Task<AdminServiceResult<NodeResource>> UpdateNodeAsync(string id, NodeInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        NodeResource node = await store.SaveNodeAsync(id, input, actor, correlation, cancellationToken);
        await RefreshDirectoryAsync();
        return AdminServiceResult<NodeResource>.Ok(node);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteNodeAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeleteAsync("nodes", id, revision, actor, correlation, cancellationToken);
        await RefreshDirectoryAsync();
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<NodeCheckResult>> CheckNodeAsync(string id, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        IReadOnlyList<NodeResource> nodes = await VisibleNodesAsync(actor, cancellationToken);
        NodeResource? node = nodes.FirstOrDefault(item => item.Id == id);
        if (node is null)
        {
            return AdminServiceResult<NodeCheckResult>.NotFound();
        }

        NodeConnection connection = await store.ConnectionByIdAsync(id, cancellationToken);
        NodeCheckResult check = await checker.CheckAsync(connection, cancellationToken);
        await store.SaveCheckAsync(id, node.Revision, check, actor, correlation, cancellationToken);
        return AdminServiceResult<NodeCheckResult>.Ok(check);
    }

    public async Task<AdminServiceResult<IReadOnlyList<ImageResource>>> ListImagesAsync(CancellationToken cancellationToken)
    {
        return AdminServiceResult<IReadOnlyList<ImageResource>>.Ok(await store.ImagesAsync(cancellationToken));
    }

    public async Task<AdminServiceResult<ImageResource>> GetImageAsync(string id, CancellationToken cancellationToken)
    {
        ImageResource? image = await store.GetImageAsync(id, cancellationToken);
        return image is null
            ? AdminServiceResult<ImageResource>.NotFound()
            : AdminServiceResult<ImageResource>.Ok(image);
    }

    public async Task<AdminServiceResult<ImageResource>> CreateImageAsync(ImageInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        ImageResource created = await store.SaveImageAsync(null, input, actor, correlation, cancellationToken);
        return AdminServiceResult<ImageResource>.Ok(created, $"/resources/images/{Uri.EscapeDataString(created.Id)}");
    }

    public async Task<AdminServiceResult<ImageResource>> UpdateImageAsync(string id, ImageInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return AdminServiceResult<ImageResource>.Ok(await store.SaveImageAsync(id, input, actor, correlation, cancellationToken));
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteImageAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        await store.DeleteAsync("images", id, revision, actor, correlation, cancellationToken);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    private async Task<IReadOnlyList<NodeResource>> VisibleNodesAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        IReadOnlyList<NodeResource> nodes = await store.NodesAsync(cancellationToken);
        return nodes.Where(node => actor.Can("nodes.read", node.Name)).ToArray();
    }

    private async Task RefreshDirectoryAsync()
    {
        // A committed mutation stays successful even if the local projection temporarily cannot refresh.
        try
        {
            await registry.RefreshAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The committed node change will be picked up by the periodic directory refresh.");
        }
    }
}

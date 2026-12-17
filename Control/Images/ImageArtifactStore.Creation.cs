using Control.Data.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace Control.Images;

public sealed partial class ImageArtifactStore
{
    // Callers already hold the access and resource locks. A repeatable-read snapshot taken before
    // acquiring the locks could hide a committed change to the node, its agent or the image.
    public static async Task EnsureCreationImageAsync(ControlDbContext context, string versionId, string hash, string nodeId, string agentId, CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
        {
            throw new InvalidOperationException("Image creation validation requires a ReadCommitted reservation transaction.");
        }

        await context.LockImagesAsync(cancellationToken);
        ImageVersion version = await FindVersionAsync(context, Id(versionId), cancellationToken) ?? throw Missing();
        ImageNodeReplica? replica = await FindReplicaAsync(context, versionId, nodeId, cancellationToken);
        string? boundAgentId = await (
            from node in context.Nodes
            join agent in context.NodeAgents on node.Id equals agent.NodeId
            where node.Id == nodeId && node.Enabled && !node.Maintenance
            select agent.AgentId).SingleOrDefaultAsync(cancellationToken);
        if (boundAgentId is null || boundAgentId != agentId
            || !version.Enabled || version.Sha256 != Hash(hash) || replica is not { Status: ImageReplicaStatus.Ready }
            || replica.AgentId != agentId || replica.Sha256 != version.Sha256 || replica.SizeBytes != version.SizeBytes || replica.VirtualSizeBytes != version.VirtualSizeBytes
            || string.IsNullOrWhiteSpace(replica.FileIdentity))
        {
            throw Conflict("The selected image is not an enabled verified Ready replica on the bound node agent.");
        }
    }
}

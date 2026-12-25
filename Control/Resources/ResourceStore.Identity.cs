using Control.Data.Context;
using Control.Data.Entity;
using Control.Security;
using Microsoft.EntityFrameworkCore;

namespace Control.Resources;

public sealed partial class ResourceStore
{
    public async Task<NodeResource> GetNodeIdentityAsync(string name, CancellationToken cancellationToken = default)
    {
        string normalizedName = ValidateNodeName(name);
        await using ControlDbContext context = database.CreateContext();
        NodeRow? row = await context.Nodes.AsNoTracking().SingleOrDefaultAsync(node => node.Name == normalizedName, cancellationToken);
        if (row is null)
        {
            throw Missing();
        }

        string? agentId = await context.NodeAgents.AsNoTracking().Where(agent => agent.NodeId == row.Id).Select(agent => agent.AgentId).SingleOrDefaultAsync(cancellationToken);
        return ToNode(row, agentId);
    }

    public async Task<NodeResource> BindAgentAsync(string nodeId, long expectedRevision, string agentId, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        if (!actor.IsSuperAdministrator)
        {
            throw new ResourceException("Only the built-in super administrator can confirm node agent identity.", StatusCodes.Status403Forbidden);
        }

        string id = ValidateNodeId(nodeId);
        string boundAgentId = ValidateIdentityUuid(agentId, "Agent identity");
        return await MutateAsync(
            async context =>
            {
                NodeResource before = await FindNodeByIdAsync(context, id, cancellationToken) ?? throw Missing();
                Revision(expectedRevision, before.Revision);
                if (before.AgentId is not null && before.AgentId != boundAgentId)
                {
                    // Initial binding is supported; changing trust needs an explicit in-flight resource remediation workflow.
                    throw Conflict("Node is already bound to another agent. Remediate related resources before running the agent replacement workflow.");
                }

                NodeAgentRow? binding = await context.NodeAgents.SingleOrDefaultAsync(row => row.NodeId == id, cancellationToken);
                if (binding is null)
                {
                    context.NodeAgents.Add(new NodeAgentRow { NodeId = id, AgentId = boundAgentId });
                }
                else
                {
                    binding.AgentId = boundAgentId;
                }

                DateTime now = DateTime.UtcNow;
                int changed = await context.Nodes.Where(row => row.Id == id && row.Revision == expectedRevision)
                    .ExecuteUpdateAsync(
                        update => update.SetProperty(row => row.Revision, row => row.Revision + 1)
                            .SetProperty(row => row.UpdatedAt, now)
                            .SetProperty(row => row.LastCheckAt, (DateTime?)null)
                            .SetProperty(row => row.LastCheckJson, (string?)null),
                        cancellationToken);
                if (changed != 1)
                {
                    throw Conflict("The resource was modified by another request. Refresh and try again.");
                }

                NodeResource after = before with { AgentId = boundAgentId, Revision = before.Revision + 1, UpdatedAt = new DateTimeOffset(now, TimeSpan.Zero), LastCheck = null };
                await AuditAsync(
                    context,
                    actor,
                    "node.agent.bind",
                    id,
                    correlation,
                    new AgentBindingAuditPayload(id, before.AgentId, before.Revision),
                    new AgentBindingAuditPayload(id, after.AgentId, after.Revision),
                    cancellationToken,
                    before.Name);
                return after;
            },
            cancellationToken);
    }

    private static string ValidateNodeId(string? value)
    {
        if (!Guid.TryParseExact(value, "N", out Guid id) || id == Guid.Empty)
        {
            throw Invalid("Node directory ID must be a valid 32-character identifier.");
        }

        return id.ToString("N");
    }

    private static string ValidateIdentityUuid(string? value, string label)
    {
        if (!Guid.TryParseExact(value, "D", out Guid id) || id == Guid.Empty)
        {
            throw Invalid($"{label} must be a valid UUID.");
        }

        return id.ToString("D");
    }

    private sealed record AgentBindingAuditPayload(string NodeId, string? AgentId, long Revision);
}

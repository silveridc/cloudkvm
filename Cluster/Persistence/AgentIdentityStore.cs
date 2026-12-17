using Cluster.Data.Context;
using Cluster.Data.Entity;
using Microsoft.EntityFrameworkCore;

namespace Cluster.Persistence;

public sealed class AgentIdentityStore(ClusterDatabaseClient database)
{
    private string? _agentId;

    public string AgentId
    {
        get
        {
            return _agentId ?? throw new InvalidOperationException("The agent identity has not been initialized.");
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await database.MigrateAsync(cancellationToken);
        await using ClusterDbContext context = database.CreateContext();
        if (!await context.AgentIdentities.AnyAsync(row => row.Id == 1, cancellationToken))
        {
            context.AgentIdentities.Add(new AgentIdentityRow { Id = 1, AgentId = Guid.NewGuid().ToString("D") });
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (ClusterDatabaseClient.IsUniqueViolation(exception))
            {
                context.ChangeTracker.Clear();
            }
        }

        string? stored = await context.AgentIdentities.Where(row => row.Id == 1).Select(row => row.AgentId).SingleOrDefaultAsync(cancellationToken);
        if (!Guid.TryParseExact(stored, "D", out Guid identity) || identity == Guid.Empty)
        {
            throw new InvalidOperationException("The durable agent identity is invalid.");
        }

        _agentId = identity.ToString("D");
    }

    public void RequireExpectedAgent(string expectedAgentId)
    {
        if (!Guid.TryParseExact(expectedAgentId, "D", out Guid expected) || expected == Guid.Empty
            || !string.Equals(expected.ToString("D"), AgentId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The expected agent identity does not match this agent.");
        }
    }
}

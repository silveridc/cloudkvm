using Control.Data.Context;
using Control.Data.Entity;
using Control.Resources;
using Control.Security;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Images;

public sealed partial class ImageArtifactStore(ControlDatabase database, AccessStore access, ResourceStore resources, IOptions<ImageArtifactOptions> options)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ImageArtifactOptions limits = options.Value;
        System.ComponentModel.DataAnnotations.Validator.ValidateObject(limits, new System.ComponentModel.DataAnnotations.ValidationContext(limits), true);
        await database.MigrateAsync(cancellationToken);

        // A second Control instance must not rewrite another instance's live stream. Durable nonterminal
        // intents stay reserved, are never replayed, and can only be resolved with authenticated node evidence.
    }

    public async Task<ImageVersion> CreateVersionAsync(ImageVersionInput input, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        ImageVersion version = NewVersion(input);
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            RequireManage(current);
            await InsertVersionAsync(context, version, current, correlation, cancellationToken);
            return version;
        },
            cancellationToken);
    }

    private ImageVersion NewVersion(ImageVersionInput input, string? fileName = null)
    {
        ImageArtifactOptions limits = options.Value;
        string name = Text(input.Name, 100);
        string family = Text(input.OsFamily, 100);
        string architecture = Text(input.Architecture, 32).ToLowerInvariant();
        if (architecture is not ("x86_64" or "aarch64"))
        {
            throw Invalid("Only x86_64 and aarch64 image architectures are supported.");
        }

        string sha256 = Hash(input.Sha256);
        if (input.SizeBytes < 104 || input.SizeBytes > limits.MaximumUploadBytes || input.VirtualSizeBytes < 1 || input.VirtualSizeBytes > limits.MaximumVirtualSizeBytes)
        {
            throw Invalid("Image physical or virtual size exceeds the configured limit.");
        }

        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new ImageVersion(id, name, family, architecture, sha256, input.SizeBytes, input.VirtualSizeBytes, fileName ?? $"img_{id}.qcow2", ImageVersionStatus.Registered, input.Enabled, 1, now, now);
    }

    private static async Task InsertVersionAsync(ControlDbContext context, ImageVersion version, AdminActor current, string correlation, CancellationToken cancellationToken)
    {
        context.ImageVersions.Add(ToRow(version));
        await context.SaveChangesAsync(cancellationToken);
        await AuditAsync(context, current, "images.version.create", version.VersionId, correlation, null, version, cancellationToken);
    }

    public async Task<IReadOnlyList<ImageVersion>> ListVersionsAsync(AdminActor actor, int limit = 100, CancellationToken cancellationToken = default)
    {
        AdminActor current = await CurrentActorAsync(actor, cancellationToken);
        IReadOnlyList<NodeResource> nodes = await resources.NodesAsync(cancellationToken);
        bool permittedNode = current.AllNodes || nodes.Any(node => current.Can("images.read", node.Name));
        if (!permittedNode)
        {
            return [];
        }

        await using ControlDbContext context = database.CreateContext();
        List<ImageVersionRow> rows = await context.ImageVersions.AsNoTracking()
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.VersionId)
            .Take(1000)
            .ToListAsync(cancellationToken);
        List<ImageVersion> versions = [];
        foreach (ImageVersionRow row in rows)
        {
            ImageVersion version = FromRow(row);
            if (current.CanImage("images.read", version.VersionId))
            {
                versions.Add(version);
                if (versions.Count >= Math.Clamp(limit, 1, 100))
                {
                    break;
                }
            }
        }

        return versions;
    }

    public async Task<ImageVersion> GetVersionAsync(string id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await CurrentActorAsync(actor, cancellationToken);
        RequireImage(current, "images.read", id);
        await using ControlDbContext context = database.CreateContext();
        return await FindVersionAsync(context, Id(id), cancellationToken) ?? throw Missing();
    }

    public async Task<ImageVersion> SetEnabledAsync(string id, ImageVersionStateInput input, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            RequireManage(current);
            ImageVersion before = await FindVersionAsync(context, Id(id), cancellationToken) ?? throw Missing();
            Revision(input.Revision, before.Revision);
            ImageVersion after = before with { Enabled = input.Enabled, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveVersionAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.version.update", id, correlation, before, after, cancellationToken);
            return after;
        },
            cancellationToken);
    }

    public async Task<IReadOnlyList<ImageNodeReplica>> ListReplicasAsync(string versionId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await CurrentActorAsync(actor, cancellationToken);
        RequireImage(current, "images.read", versionId);
        await using ControlDbContext context = database.CreateContext();
        string normalizedVersionId = Id(versionId);
        List<ReplicaNodeJoin> rows = await (
            from replica in context.ImageReplicas.AsNoTracking()
            join node in context.Nodes.AsNoTracking() on replica.NodeId equals node.Id
            join agent in context.NodeAgents.AsNoTracking() on node.Id equals agent.NodeId into agents
            from agent in agents.DefaultIfEmpty()
            where replica.VersionId == normalizedVersionId
            orderby replica.NodeId
            select new ReplicaNodeJoin(replica, node.Name, agent == null ? null : agent.AgentId))
            .Take(1000)
            .ToListAsync(cancellationToken);
        List<ImageNodeReplica> replicas = [];
        foreach (ReplicaNodeJoin row in rows)
        {
            ImageNodeReplica replica = Deserialize<ImageNodeReplica>(row.Replica.Payload);
            if (current.CanImage("images.read", versionId, row.Node))
            {
                replicas.Add(replica with { Node = row.Node, Status = row.AgentId == replica.AgentId ? replica.Status : ImageReplicaStatus.Unknown });
            }
        }

        return replicas;
    }

    public async Task<ImageUploadIntent> CreateUploadAsync(ImageUploadInput input, string idempotencyKey, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        string key = Text(idempotencyKey, 128);
        string versionId = Id(input.VersionId);
        string nodeName = Text(input.Node, 63).ToLowerInvariant();
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            RequireImage(current, "images.upload", versionId, nodeName);
            NodeResource node = await RequireNodeAsync(nodeName, cancellationToken);
            NodeResource identity = await resources.GetNodeIdentityAsync(node.Name, cancellationToken);
            string agentId = identity.AgentId ?? throw Conflict("Bind the node's authenticated agent identity before uploading images.");
            ImageVersionRow versionRow = await FindVersionRowAsync(context, versionId, cancellationToken) ?? throw Missing();
            ImageVersion version = FromRow(versionRow);
            string scope = Digest($"{current.Id}\n{node.Id}\n{key}");
            string fingerprint = Digest($"{versionId}\n{node.Id}\n{agentId}\n{version.Sha256}\n{version.SizeBytes}\n{version.VirtualSizeBytes}");
            ImageUploadRow? existing = await context.ImageUploads.SingleOrDefaultAsync(row => row.ScopeHash == scope, cancellationToken);
            if (existing is not null)
            {
                if (existing.Fingerprint != fingerprint)
                {
                    throw Conflict("Idempotency-Key was already used with different image parameters.");
                }

                return Deserialize<ImageUploadIntent>(existing.Payload);
            }

            Revision(input.VersionRevision, version.Revision);
            if (!version.Enabled)
            {
                throw Conflict("The image version is disabled.");
            }

            await RequireNoUnresolvedReplicaAttemptAsync(context, versionId, node.Id, cancellationToken);
            await RequireUploadQuotaAsync(context, current.Id, node.Id, version.SizeBytes, cancellationToken);
            ImageReplicaRow? replicaRow = await FindReplicaRowAsync(context, versionId, node.Id, cancellationToken);
            ImageNodeReplica? replica = replicaRow is null ? null : Deserialize<ImageNodeReplica>(replicaRow.Payload);
            if (replica is { Status: ImageReplicaStatus.Ready })
            {
                throw Conflict("This node already has an immutable replica record, possibly on an earlier agent. Existing replicas cannot be replaced; use a new image version.");
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            ImageUploadIntent upload = new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), versionId, node.Id, node.Name, agentId, current.Id, version.Sha256, version.SizeBytes, version.VirtualSizeBytes, ImageUploadStatus.Pending, 1, now, now);
            context.ImageUploads.Add(ToRow(upload, scope, fingerprint));
            await context.SaveChangesAsync(cancellationToken);
            await AuditAsync(context, current, "images.upload.create", upload.UploadId, correlation, null, upload, cancellationToken, node.Name);
            return upload;
        },
            cancellationToken);
    }

    public async Task<ImageUploadIntent> GetUploadAsync(string id, AdminActor actor, CancellationToken cancellationToken = default)
    {
        AdminActor current = await CurrentActorAsync(actor, cancellationToken);
        await using ControlDbContext context = database.CreateContext();
        ImageUploadIntent upload = await FindUploadAsync(context, Id(id), cancellationToken) ?? throw Missing();
        RequireUploadOwner(current, upload);
        return upload;
    }

    public async Task<ImageUploadIntent> CancelUploadAsync(string id, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadRow row = await FindUploadRowAsync(context, Id(id), cancellationToken) ?? throw Missing();
            ImageUploadIntent before = FromRow(row);
            RequireUploadOwner(current, before);
            Revision(revision, before.Revision);
            if (before.Status != ImageUploadStatus.Pending)
            {
                throw Conflict("Only an upload that has never started can be cancelled. Started or unknown attempts require node receipt reconciliation.");
            }

            ImageUploadIntent after = before with { Status = ImageUploadStatus.Cancelled, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.upload.cancel", id, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken);
    }

    public async Task<ImageCreationSource> ResolveForCreationAsync(string? versionId, string? basename, string nodeId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            NodeResource node = (await resources.NodesAsync(cancellationToken)).SingleOrDefault(item => item.Id == nodeId) ?? throw Missing();
            await RequireNodeAsync(node.Name, cancellationToken);
            NodeResource identity = await resources.GetNodeIdentityAsync(node.Name, cancellationToken);
            if (string.IsNullOrWhiteSpace(identity.AgentId))
            {
                throw Conflict("The node has no confirmed agent identity.");
            }

            ImageVersion? version = null;
            ImageNodeReplica? replica = null;
            if (!string.IsNullOrWhiteSpace(versionId))
            {
                version = await FindVersionAsync(context, Id(versionId), cancellationToken);
                replica = await FindReplicaAsync(context, versionId, nodeId, cancellationToken);
                if (!string.IsNullOrWhiteSpace(basename) && replica?.FileName != basename)
                {
                    throw Conflict("The supplied base image does not match the immutable version replica.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(basename))
            {
                List<ImageReplicaRow> candidateRows = await context.ImageReplicas.AsNoTracking()
                    .Where(row => row.NodeId == nodeId && row.State == nameof(ImageReplicaStatus.Ready))
                    .Take(1000)
                    .ToListAsync(cancellationToken);
                List<ImageNodeReplica> matches = candidateRows
                    .Select(row => Deserialize<ImageNodeReplica>(row.Payload))
                    .Where(candidate => candidate.FileName == basename && candidate.AgentId == identity.AgentId && current.CanImage("images.use", candidate.VersionId, node.Name))
                    .ToList();

                if (matches.Count == 1)
                {
                    replica = matches[0];
                    version = await FindVersionAsync(context, replica.VersionId, cancellationToken);
                }
            }

            if (version is null || replica is null || !version.Enabled || replica.Status != ImageReplicaStatus.Ready || replica.AgentId != identity.AgentId || replica.Sha256 != version.Sha256 || replica.SizeBytes != version.SizeBytes || replica.VirtualSizeBytes != version.VirtualSizeBytes)
            {
                throw Conflict("Select an enabled immutable image version with a verified Ready replica on this node; unverified baseImage filenames are not accepted.");
            }

            RequireImage(current, "images.use", version.VersionId, node.Name);
            return new ImageCreationSource(version.VersionId, replica.FileName, version.Sha256, replica.AgentId, node.Id, replica.FileIdentity, version.SizeBytes, version.VirtualSizeBytes, version.Architecture, version.Revision, replica.Revision);
        },
            cancellationToken);
    }

    private async Task<NodeResource> RequireNodeAsync(string name, CancellationToken cancellationToken)
    {
        NodeResource node = (await resources.NodesAsync(cancellationToken)).SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw Missing();
        if (!node.Enabled || node.Maintenance)
        {
            throw Conflict("The node is disabled or in maintenance.");
        }

        return node;
    }

    private async Task<AdminActor> CurrentActorAsync(AdminActor actor, CancellationToken cancellationToken)
    {
        return await access.GetActorAsync(actor.Id, cancellationToken) ?? throw Forbidden();
    }

    private async Task<T> MutateAsync<T>(AdminActor actor, Func<ControlDbContext, AdminActor, Task<T>> action, CancellationToken cancellationToken, bool allowRevokedActor = false)
    {
        try
        {
            await using ControlDbContext context = database.CreateContext();
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await context.LockAccessAsync(cancellationToken);
            AdminActor? current = await access.GetActorAsync(actor.Id, cancellationToken);
            if (current is null && !allowRevokedActor)
            {
                throw Forbidden();
            }

            await context.LockResourcesAsync(cancellationToken);
            await context.LockImagesAsync(cancellationToken);
            T result = await action(context, current ?? actor);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception) when (ControlDatabase.IsUniqueViolation(exception) || ControlDatabase.IsForeignKeyViolation(exception))
        {
            throw Conflict("The image resource is already present or a referenced resource changed.");
        }
    }

    private static void RequireManage(AdminActor actor)
    {
        if (!actor.Can("images.manage") || !actor.AllNodes || !actor.AllImageVersions)
        {
            throw Forbidden();
        }
    }

    private static void RequireImage(AdminActor actor, string permission, string versionId, string? node = null)
    {
        if (!actor.CanImage(permission, versionId, node))
        {
            throw Forbidden();
        }
    }

    private static void RequireUploadOwner(AdminActor actor, ImageUploadIntent upload)
    {
        if (actor.Id != upload.ActorId && !actor.IsSuperAdministrator)
        {
            throw Forbidden();
        }

        RequireImage(actor, "images.upload", upload.VersionId, upload.Node);
    }

    private static async Task RequireNoUnresolvedReplicaAttemptAsync(ControlDbContext context, string versionId, string nodeId, CancellationToken cancellationToken)
    {
        bool exists = await context.ImageUploads.AsNoTracking().AnyAsync(
            row => row.VersionId == versionId && row.NodeId == nodeId && row.State != nameof(ImageUploadStatus.Ready) && row.State != nameof(ImageUploadStatus.Cancelled) && row.State != nameof(ImageUploadStatus.Failed),
            cancellationToken);
        if (exists)
        {
            throw Conflict("This version already has an unresolved upload attempt on this node; reconcile the original receipt rather than creating a new attempt.");
        }
    }

    private async Task RequireUploadQuotaAsync(ControlDbContext context, string actorId, string nodeId, long bytes, CancellationToken cancellationToken, string? existingFileName = null)
    {
        List<ImageUploadRow> rows = await context.ImageUploads.AsNoTracking()
            .Where(row => (row.ActorId == actorId || row.NodeId == nodeId)
                && row.State != nameof(ImageUploadStatus.Ready)
                && row.State != nameof(ImageUploadStatus.Cancelled)
                && row.State != nameof(ImageUploadStatus.Failed))
            .ToListAsync(cancellationToken);
        int actorCount = 0;
        int nodeCount = 0;
        long reserved = 0;
        foreach (ImageUploadRow row in rows)
        {
            if (row.ActorId == actorId)
            {
                actorCount++;
            }

            if (row.NodeId == nodeId)
            {
                if (existingFileName is not null && FromRow(row).ExistingFileName == existingFileName)
                {
                    throw Conflict("This file already has an unresolved registration on this node.");
                }

                nodeCount++;
                reserved = checked(reserved + row.SizeBytes);
            }
        }

        if (actorCount >= options.Value.MaximumConcurrentUploadsPerActor || nodeCount >= options.Value.MaximumConcurrentUploadsPerNode || bytes > options.Value.MaximumReservedBytesPerNode - reserved)
        {
            throw Conflict("Image upload concurrency or staging quota is exhausted; unknown attempts remain reserved until reconciled.");
        }
    }

    private static Task AuditAsync(ControlDbContext context, AdminActor actor, string action, string target, string correlation, object? before, object? after, CancellationToken cancellationToken, string? node = null)
    {
        return AuditWriter.WriteAsync(context, new AuditEntry(actor.Id, actor.UserName, action, target, "succeeded", node, CorrelationId: correlation, Changes: Serialize(new ImageAuditDiffPayload(before, after))), cancellationToken);
    }

    private sealed record ReplicaNodeJoin(ImageReplicaRow Replica, string Node, string? AgentId);

    private sealed record ImageAuditDiffPayload(object? Before, object? After);

    private static async Task<ImageVersionRow?> FindVersionRowAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        return await context.ImageVersions.AsNoTracking().SingleOrDefaultAsync(row => row.VersionId == id, cancellationToken);
    }

    private static async Task<ImageVersion?> FindVersionAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        ImageVersionRow? row = await FindVersionRowAsync(context, id, cancellationToken);
        return row is null ? null : FromRow(row);
    }

    private static async Task<ImageUploadRow?> FindUploadRowAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        return await context.ImageUploads.AsNoTracking().SingleOrDefaultAsync(row => row.UploadId == id, cancellationToken);
    }

    private static async Task<ImageUploadIntent?> FindUploadAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        ImageUploadRow? row = await FindUploadRowAsync(context, id, cancellationToken);
        return row is null ? null : FromRow(row);
    }

    private static async Task<ImageReplicaRow?> FindReplicaRowAsync(ControlDbContext context, string versionId, string nodeId, CancellationToken cancellationToken)
    {
        return await context.ImageReplicas.AsNoTracking().SingleOrDefaultAsync(
            row => row.VersionId == versionId && row.NodeId == nodeId,
            cancellationToken);
    }

    private static async Task<ImageNodeReplica?> FindReplicaAsync(ControlDbContext context, string versionId, string nodeId, CancellationToken cancellationToken)
    {
        ImageReplicaRow? row = await FindReplicaRowAsync(context, versionId, nodeId, cancellationToken);
        return row is null ? null : Deserialize<ImageNodeReplica>(row.Payload);
    }

    private static async Task SaveVersionAsync(ControlDbContext context, ImageVersion after, CancellationToken cancellationToken)
    {
        int updated = await context.ImageVersions.Where(row => row.VersionId == after.VersionId && row.Revision == after.Revision - 1)
            .ExecuteUpdateAsync(
                setters => setters
                .SetProperty(row => row.Enabled, after.Enabled)
                .SetProperty(row => row.State, after.Status.ToString())
                .SetProperty(row => row.Revision, after.Revision)
                .SetProperty(row => row.Payload, Serialize(after))
                .SetProperty(row => row.UpdatedAt, after.UpdatedAt.UtcDateTime),
                cancellationToken);
        if (updated != 1)
        {
            throw Conflict("The image resource changed; reload its current revision.");
        }
    }

    private static async Task SaveUploadAsync(ControlDbContext context, ImageUploadIntent after, CancellationToken cancellationToken)
    {
        int updated = await context.ImageUploads.Where(row => row.UploadId == after.UploadId && row.Revision == after.Revision - 1)
            .ExecuteUpdateAsync(
                setters => setters
                .SetProperty(row => row.State, after.Status.ToString())
                .SetProperty(row => row.Revision, after.Revision)
                .SetProperty(row => row.Payload, Serialize(after))
                .SetProperty(row => row.UpdatedAt, after.UpdatedAt.UtcDateTime),
                cancellationToken);
        if (updated != 1)
        {
            throw Conflict("The upload changed; reload its current revision.");
        }
    }

    private static ImageVersionRow ToRow(ImageVersion version)
    {
        return new ImageVersionRow
        {
            VersionId = version.VersionId,
            Enabled = version.Enabled,
            State = version.Status.ToString(),
            Revision = version.Revision,
            Payload = Serialize(version),
            CreatedAt = version.CreatedAt.UtcDateTime,
            UpdatedAt = version.UpdatedAt.UtcDateTime,
        };
    }

    private static ImageVersion FromRow(ImageVersionRow row)
    {
        return Deserialize<ImageVersion>(row.Payload);
    }

    private static ImageUploadRow ToRow(ImageUploadIntent upload, string scope, string fingerprint)
    {
        return new ImageUploadRow
        {
            UploadId = upload.UploadId,
            VersionId = upload.VersionId,
            NodeId = upload.NodeId,
            ActorId = upload.ActorId,
            ScopeHash = scope,
            Fingerprint = fingerprint,
            State = upload.Status.ToString(),
            SizeBytes = upload.SizeBytes,
            Revision = upload.Revision,
            CommitAuthorized = false,
            Payload = Serialize(upload),
            CreatedAt = upload.CreatedAt.UtcDateTime,
            UpdatedAt = upload.UpdatedAt.UtcDateTime,
        };
    }

    private static ImageUploadIntent FromRow(ImageUploadRow row)
    {
        return Deserialize<ImageUploadIntent>(row.Payload);
    }

    private static string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, _json);
    }

    private static T Deserialize<T>(string value)
    {
        return JsonSerializer.Deserialize<T>(value, _json) ?? throw new InvalidOperationException("The persisted image record is invalid.");
    }

    private static string Text(string? value, int maximum)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length < 1 || text.Length > maximum || text.Any(char.IsControl))
        {
            throw Invalid("A required image field is empty, too long, or contains control characters.");
        }

        return text;
    }

    private static string Id(string value)
    {
        if (!Guid.TryParseExact(value, "N", out Guid result) || result == Guid.Empty)
        {
            throw Invalid("An immutable image identifier must be a 32-character UUID.");
        }

        return result.ToString("N");
    }

    private static string Hash(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Invalid("A complete SHA-256 digest is required.");
        }

        string hash = value.Trim().ToLowerInvariant();
        if (hash.Length != 64 || hash.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw Invalid("A complete SHA-256 digest is required.");
        }

        return hash;
    }

    private static string Digest(string value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    private static void Revision(long expected, long actual)
    {
        if (expected < 1 || expected != actual)
        {
            throw Conflict("The image resource changed; reload its current revision.");
        }
    }

    private static ResourceException Invalid(string message)
    {
        return new(message, StatusCodes.Status400BadRequest);
    }

    private static ResourceException Conflict(string message)
    {
        return new(message, StatusCodes.Status409Conflict);
    }

    private static ResourceException Missing()
    {
        return new("Image resource not found.", StatusCodes.Status404NotFound);
    }

    private static ResourceException Forbidden()
    {
        return new("Permission denied.", StatusCodes.Status403Forbidden);
    }
}

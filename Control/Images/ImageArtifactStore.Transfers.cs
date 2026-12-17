using Control.Data.Context;
using Control.Data.Entity;
using Control.Resources;
using Control.Security;
using Microsoft.EntityFrameworkCore;

namespace Control.Images;

public sealed partial class ImageArtifactStore
{
    public Task<ImageUploadIntent> BeginTransferAsync(string uploadId, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return TransitionAsync(uploadId, revision, ImageUploadStatus.Pending, ImageUploadStatus.Receiving, actor, correlation, cancellationToken);
    }

    public async Task<ImageUploadIntent> RecordValidatedAsync(string uploadId, long revision, ImageReplicaEvidence evidence, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await RequireTransferAsync(context, uploadId, current, cancellationToken);
            Revision(revision, before.Revision);
            if (before.Status != ImageUploadStatus.Receiving)
            {
                throw Conflict("Only a receiving upload can accept validation evidence.");
            }

            ValidateEvidence(before, evidence);
            int validated = await context.ImageUploads.Where(upload => upload.UploadId == before.UploadId && upload.Revision == before.Revision)
                .ExecuteUpdateAsync(setters => setters.SetProperty(upload => upload.EvidenceJson, Serialize(evidence)), cancellationToken);
            if (validated != 1)
            {
                throw Conflict("The upload changed; reload its current revision.");
            }

            ImageUploadIntent after = before with { Status = ImageUploadStatus.Validated, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.upload.validated", uploadId, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken);
    }

    // This transaction commits before the duplex Commit frame is sent. Authentication and scope are read afresh.
    public Task<ImageUploadIntent> AuthorizeCommitAsync(string uploadId, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return TransitionAsync(uploadId, revision, ImageUploadStatus.Validated, ImageUploadStatus.Publishing, actor, correlation, cancellationToken);
    }

    // Publishing is a host fact, not a new grant: revocation after Commit cannot erase a verified receipt.
    // Callers must obtain evidence from the expected authenticated node, never a management request body.
    public async Task<ImageUploadIntent> RecordPublishedAsync(string uploadId, long revision, ImageReplicaEvidence evidence, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadRow beforeRow = await FindUploadRowAsync(context, Id(uploadId), cancellationToken) ?? throw Missing();
            ImageUploadIntent before = FromRow(beforeRow);
            if (actor.Id != before.ActorId && !current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            ValidateEvidence(before, evidence);
            if (before.Status == ImageUploadStatus.Ready)
            {
                ImageNodeReplica? existing = await FindReplicaAsync(context, before.VersionId, before.NodeId, cancellationToken);
                if (existing?.FileIdentity == evidence.FileIdentity && existing.AgentId == evidence.AgentId && existing.FileName == evidence.FileName)
                {
                    return before;
                }

                throw Conflict("The published receipt conflicts with the existing immutable replica.");
            }

            Revision(revision, before.Revision);
            if (before.Status is not (ImageUploadStatus.Publishing or ImageUploadStatus.Unknown))
            {
                throw Conflict("This upload has no committed publication intent.");
            }

            if (beforeRow.EvidenceJson is null || !beforeRow.CommitAuthorized)
            {
                throw Conflict("This upload has no durably authorized commit or validated evidence.");
            }

            ImageReplicaEvidence validated = Deserialize<ImageReplicaEvidence>(beforeRow.EvidenceJson);
            if (validated != evidence)
            {
                throw Conflict("Publication did not preserve the validated immutable file identity.");
            }

            return await SavePublishedAsync(context, beforeRow, before, evidence, current, correlation, cancellationToken);
        },
            cancellationToken,
            true);
    }

    // The audit gate commits before any node staging cleanup, including absent-attempt fencing.
    public async Task<ImageUploadIntent> AuthorizeAbortAsync(string uploadId, long revision, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await FindUploadAsync(context, Id(uploadId), cancellationToken) ?? throw Missing();
            RequireUploadOwner(current, before);
            Revision(revision, before.Revision);
            if (before.Status is ImageUploadStatus.Pending or ImageUploadStatus.Ready or ImageUploadStatus.Cancelled or ImageUploadStatus.Failed)
            {
                throw Conflict("Only a started unresolved upload can authorize an abort.");
            }

            NodeResource identity = await resources.GetNodeIdentityAsync(before.Node, cancellationToken);
            if (identity.Id != before.NodeId || identity.AgentId != before.AgentId)
            {
                throw Conflict("The original node agent identity is no longer bound.");
            }

            ImageUploadIntent after = before with { Status = ImageUploadStatus.Unknown, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.upload.abort-authorized", uploadId, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken);
    }

    // Only a Failed node receipt with a terminal tombstone and no remaining staging/publication may release quota.
    public async Task<ImageUploadIntent> RecordFailedAsync(string uploadId, ImageTerminalEvidence evidence, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await FindUploadAsync(context, Id(uploadId), cancellationToken) ?? throw Missing();
            if (actor.Id != before.ActorId && !current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            if (evidence.UploadId != before.UploadId || evidence.AttemptId != before.AttemptId || evidence.VersionId != before.VersionId || evidence.AgentId != before.AgentId || evidence.Sha256 != before.Sha256 || evidence.SizeBytes != before.SizeBytes || evidence.PublicationIntent || evidence.ReservedBytes != 0)
            {
                throw Conflict("A terminal failed attempt with no publication and no reserved staging is required.");
            }

            if (before.Status == ImageUploadStatus.Failed)
            {
                return before;
            }

            if (before.Status is ImageUploadStatus.Ready or ImageUploadStatus.Cancelled or ImageUploadStatus.Pending)
            {
                throw Conflict("This upload cannot accept a failed transfer receipt.");
            }

            ImageUploadIntent after = before with { Status = ImageUploadStatus.Failed, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.upload.failed", uploadId, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken,
            true);
    }

    public async Task<ImageUploadIntent> MarkUnknownAsync(string uploadId, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await FindUploadAsync(context, Id(uploadId), cancellationToken) ?? throw Missing();
            if (actor.Id != before.ActorId && !current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            if (before.Status is ImageUploadStatus.Ready or ImageUploadStatus.Cancelled or ImageUploadStatus.Failed or ImageUploadStatus.Unknown)
            {
                return before;
            }

            if (before.Status == ImageUploadStatus.Pending)
            {
                throw Conflict("An upload which has never started is not unknown.");
            }

            ImageUploadIntent after = before with { Status = ImageUploadStatus.Unknown, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, "images.upload.unknown", uploadId, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken,
            true);
    }

    private async Task<ImageUploadIntent> TransitionAsync(string uploadId, long revision, ImageUploadStatus expected, ImageUploadStatus target, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await RequireTransferAsync(context, uploadId, current, cancellationToken);
            Revision(revision, before.Revision);
            if (before.Status != expected)
            {
                throw Conflict("The upload is not in the expected state; started attempts are never replayed.");
            }

            ImageUploadIntent after = before with { Status = target, Revision = before.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            if (target == ImageUploadStatus.Publishing)
            {
                int authorized = await context.ImageUploads.Where(row => row.UploadId == before.UploadId && row.Revision == before.Revision && row.EvidenceJson != null)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.CommitAuthorized, true), cancellationToken);
                if (authorized != 1)
                {
                    throw Conflict("The upload has no durable validation evidence.");
                }
            }

            await SaveUploadAsync(context, after, cancellationToken);
            await AuditAsync(context, current, target == ImageUploadStatus.Receiving ? "images.upload.begin" : "images.upload.commit-authorized", uploadId, correlation, before, after, cancellationToken, before.Node);
            return after;
        },
            cancellationToken);
    }

    private async Task<ImageUploadIntent> RequireTransferAsync(ControlDbContext context, string uploadId, AdminActor actor, CancellationToken cancellationToken)
    {
        ImageUploadIntent upload = await FindUploadAsync(context, Id(uploadId), cancellationToken) ?? throw Missing();
        RequireUploadOwner(actor, upload);
        if (upload.ExistingFileName is not null && !actor.IsSuperAdministrator)
        {
            throw Forbidden();
        }

        ImageVersion version = await FindVersionAsync(context, upload.VersionId, cancellationToken) ?? throw Missing();
        if (!version.Enabled || upload.Sha256 != version.Sha256 || upload.SizeBytes != version.SizeBytes || upload.VirtualSizeBytes != version.VirtualSizeBytes)
        {
            throw Conflict("The image version is disabled or no longer matches the upload.");
        }

        NodeResource node = await RequireNodeAsync(upload.Node, cancellationToken);
        NodeResource identity = await resources.GetNodeIdentityAsync(upload.Node, cancellationToken);
        if (node.Id != upload.NodeId || identity.Id != upload.NodeId || identity.AgentId != upload.AgentId)
        {
            throw Conflict("The node or confirmed agent identity changed during the upload.");
        }

        return upload;
    }

    private static void ValidateEvidence(ImageUploadIntent upload, ImageReplicaEvidence evidence)
    {
        if (evidence.UploadId != upload.UploadId || evidence.AttemptId != upload.AttemptId || evidence.VersionId != upload.VersionId || evidence.AgentId != upload.AgentId || evidence.Sha256 != upload.Sha256 || evidence.SizeBytes != upload.SizeBytes || evidence.VirtualSizeBytes != upload.VirtualSizeBytes)
        {
            throw Conflict("The node receipt does not match this exact upload attempt.");
        }

        string expectedFileName = upload.ExistingFileName ?? $"img_{upload.VersionId}.qcow2";
        if (evidence.FileName != expectedFileName || string.IsNullOrWhiteSpace(evidence.FileIdentity) || evidence.FileIdentity.Length > 1024 || evidence.FileIdentity.Any(char.IsControl) || string.IsNullOrWhiteSpace(evidence.ValidationVersion) || evidence.ValidationVersion.Length > 100 || evidence.ValidationVersion.Any(char.IsControl))
        {
            throw Conflict("The node did not return a valid immutable image identity and validator version.");
        }
    }

    private static async Task<ImageUploadIntent> SavePublishedAsync(ControlDbContext context, ImageUploadRow uploadRow, ImageUploadIntent before, ImageReplicaEvidence evidence, AdminActor current, string correlation, CancellationToken cancellationToken)
    {
        ImageVersionRow versionRow = await FindVersionRowAsync(context, before.VersionId, cancellationToken) ?? throw Missing();
        ImageVersion version = FromRow(versionRow);
        ImageReplicaRow? previousReplicaRow = await FindReplicaRowAsync(context, before.VersionId, before.NodeId, cancellationToken);
        ImageNodeReplica? previousReplica = previousReplicaRow is null ? null : Deserialize<ImageNodeReplica>(previousReplicaRow.Payload);
        if (previousReplica is { Status: ImageReplicaStatus.Ready } && (previousReplica.FileIdentity != evidence.FileIdentity || previousReplica.AgentId != evidence.AgentId || previousReplica.FileName != evidence.FileName))
        {
            throw Conflict("A different Ready replica is already registered; replacement is forbidden.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ImageNodeReplica replica = new(before.VersionId, before.NodeId, before.Node, before.AgentId, evidence.FileName, evidence.Sha256, evidence.SizeBytes, evidence.VirtualSizeBytes, ImageReplicaStatus.Ready, evidence.FileIdentity, evidence.ValidationVersion, (previousReplica?.Revision ?? 0) + 1, now);
        await SaveReplicaAsync(context, replica, previousReplicaRow, cancellationToken);
        ImageVersion afterVersion = version with { Status = ImageVersionStatus.Ready, Revision = version.Revision + 1, UpdatedAt = now };
        await SaveVersionAsync(context, afterVersion, cancellationToken);
        ImageUploadIntent after = before with { Status = ImageUploadStatus.Ready, Revision = before.Revision + 1, UpdatedAt = now };
        if (uploadRow.Revision != before.Revision)
        {
            throw Conflict("The upload changed; reload its current revision.");
        }

        await SaveUploadAsync(context, after, cancellationToken);
        await AuditAsync(context, current, "images.upload.publish", before.UploadId, correlation, new ImagePublishAuditPayload(before, previousReplica), new ImagePublishAuditPayload(after, replica), cancellationToken, before.Node);
        return after;
    }

    private static async Task SaveReplicaAsync(ControlDbContext context, ImageNodeReplica replica, ImageReplicaRow? before, CancellationToken cancellationToken)
    {
        ImageReplicaRow after = new()
        {
            VersionId = replica.VersionId,
            NodeId = replica.NodeId,
            AgentId = replica.AgentId,
            State = replica.Status.ToString(),
            Revision = replica.Revision,
            Payload = Serialize(replica),
            ObservedAt = replica.ObservedAt.UtcDateTime,
        };
        if (before is null)
        {
            context.ImageReplicas.Add(after);
            return;
        }

        int updated = await context.ImageReplicas.Where(row => row.VersionId == before.VersionId && row.NodeId == before.NodeId && row.Revision == before.Revision)
            .ExecuteUpdateAsync(
                update => update
                .SetProperty(row => row.AgentId, after.AgentId)
                .SetProperty(row => row.State, after.State)
                .SetProperty(row => row.Revision, after.Revision)
                .SetProperty(row => row.Payload, after.Payload)
                .SetProperty(row => row.ObservedAt, after.ObservedAt),
                cancellationToken);
        if (updated != 1)
        {
            throw Conflict("The image replica changed; reload its current revision.");
        }
    }

    private sealed record ImagePublishAuditPayload(ImageUploadIntent Upload, ImageNodeReplica? Replica);
}

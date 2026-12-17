using Control.Data.Context;
using Control.Data.Entity;
using Control.Resources;
using Control.Security;
using Kvm.Protos;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Control.Images;

public sealed partial class ImageArtifactStore
{
    private static readonly Regex _existingFileName = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,56}\\.qcow2\\z", RegexOptions.CultureInvariant);

    // Evidence must come from an exact Ready receipt on the pinned authenticated agent.
    // Unlike streamed uploads, read-only existing-file registration can finish before Control admits its result.
    public async Task<ImageUploadIntent> RecordExistingReadyAsync(string uploadId, long revision, ImageReplicaEvidence evidence, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            ImageUploadIntent before = await RequireTransferAsync(context, uploadId, current, cancellationToken);
            if (before.ExistingFileName is null || !current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            ValidateEvidence(before, evidence);
            if (before.Status == ImageUploadStatus.Ready)
            {
                ImageNodeReplica? replica = await FindReplicaAsync(context, before.VersionId, before.NodeId, cancellationToken);
                if (replica?.FileIdentity == evidence.FileIdentity && replica.AgentId == evidence.AgentId && replica.FileName == evidence.FileName)
                {
                    return before;
                }

                throw Conflict("The existing-file receipt conflicts with the admitted immutable replica.");
            }

            Revision(revision, before.Revision);
            if (before.Status is not (ImageUploadStatus.Receiving or ImageUploadStatus.Validated or ImageUploadStatus.Publishing or ImageUploadStatus.Unknown))
            {
                throw Conflict("Existing-file admission requires a started unresolved registration attempt.");
            }

            ImageUploadRow row = await FindUploadRowAsync(context, before.UploadId, cancellationToken) ?? throw Missing();
            if (row.EvidenceJson is string json && Deserialize<ImageReplicaEvidence>(json) != evidence)
            {
                throw Conflict("The existing-file receipt changed its previously validated identity.");
            }

            int updated = await context.ImageUploads.Where(upload => upload.UploadId == row.UploadId && upload.Revision == row.Revision)
                .ExecuteUpdateAsync(
                    setters => setters
                    .SetProperty(upload => upload.EvidenceJson, Serialize(evidence))
                    .SetProperty(upload => upload.CommitAuthorized, true),
                    cancellationToken);
            if (updated != 1)
            {
                throw Conflict("The upload changed; reload its current revision.");
            }

            await AuditAsync(context, current, "images.existing.admit", uploadId, correlation, before, evidence, cancellationToken, before.Node);
            return await SavePublishedAsync(context, row, before, evidence, current, correlation, cancellationToken);
        },
            cancellationToken);
    }

    // The adapter must first confirm this basename was returned by the authenticated node inventory.
    // It must then use the same isolated validator as uploads, not catalog metadata or a caller's path.
    public async Task<ImageUploadIntent> BeginExistingRegistrationAsync(ImageExistingRegistrationInput input, string idempotencyKey, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        if (input.FileName is null || !_existingFileName.IsMatch(input.FileName))
        {
            throw Invalid("Existing images must be discovered qcow2 basenames in the configured image root.");
        }

        string versionId = Id(input.VersionId);
        string nodeName = Text(input.Node, 63).ToLowerInvariant();
        string key = Text(idempotencyKey, 128);
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            if (!current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            RequireImage(current, "images.upload", versionId, nodeName);
            NodeResource node = await RequireNodeAsync(nodeName, cancellationToken);
            NodeResource identity = await resources.GetNodeIdentityAsync(nodeName, cancellationToken);
            string agentId = identity.AgentId ?? throw Conflict("Bind the node agent before validating an existing image.");
            ImageVersion version = await FindVersionAsync(context, versionId, cancellationToken) ?? throw Missing();
            string scope = Digest($"existing\n{current.Id}\n{node.Id}\n{key}");
            string fingerprint = Digest($"{versionId}\n{node.Id}\n{agentId}\n{version.Sha256}\n{version.SizeBytes}\n{version.VirtualSizeBytes}\n{input.FileName}");
            ImageUploadRow? existing = await context.ImageUploads.SingleOrDefaultAsync(row => row.ScopeHash == scope, cancellationToken);
            if (existing is not null)
            {
                if (existing.Fingerprint != fingerprint)
                {
                    throw Conflict("Idempotency-Key was already used with a different existing image.");
                }

                return Deserialize<ImageUploadIntent>(existing.Payload);
            }

            Revision(input.VersionRevision, version.Revision);
            return await ReserveExistingAsync(context, current, node, agentId, version, input.FileName, scope, fingerprint, correlation, cancellationToken);
        },
            cancellationToken);
    }

    // Only the pinned agent supplies image metadata. Reserve the version and attempt in one transaction.
    public async Task<ImageUploadIntent> BeginPathRegistrationAsync(
        ImagePathRegistrationInput input,
        string expectedNodeId,
        InspectImagePathReply inspection,
        string idempotencyKey,
        AdminActor actor,
        string correlation,
        CancellationToken cancellationToken = default)
    {
        string fileName = inspection.FileName;
        if (!_existingFileName.IsMatch(fileName) || fileName.Contains("..", StringComparison.Ordinal)
            || !inspection.Directory.StartsWith('/') || (input.Path != fileName && input.Path != $"{inspection.Directory.TrimEnd('/')}/{fileName}"))
        {
            throw Invalid("Only a direct qcow2 file in the configured template directory can be registered.");
        }

        string? versionId = input.VersionId is null ? null : Id(input.VersionId);
        bool hasMetadata = input.Name is not null || input.OsFamily is not null || input.Architecture is not null;
        if (versionId is null ? input.VersionRevision is not null : input.VersionRevision is null or <= 0 || hasMetadata)
        {
            throw Invalid("Supply either new version metadata or an existing version and its revision.");
        }

        string nodeName = Text(input.Node, 63).ToLowerInvariant();
        string key = Text(idempotencyKey, 128);
        string agentId = inspection.AgentId;
        string sha256 = Hash(inspection.Sha256);
        string fingerprint = Digest(Serialize(new ImageRegistrationFingerprintPayload(input, agentId, fileName, sha256, inspection.SizeBytes, inspection.VirtualSizeBytes)));
        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            RequireManage(current);
            if (!current.IsSuperAdministrator || !current.Can("inventory.read", nodeName) || !current.Can("images.upload", nodeName))
            {
                throw Forbidden();
            }

            NodeResource node = await RequireNodeAsync(nodeName, cancellationToken);
            NodeResource identity = await resources.GetNodeIdentityAsync(nodeName, cancellationToken);
            if (node.Id != expectedNodeId || identity.Id != expectedNodeId || string.IsNullOrEmpty(agentId) || identity.AgentId != agentId)
            {
                throw Conflict("The node or its agent changed during image inspection.");
            }

            string scope = Digest($"path\n{current.Id}\n{node.Id}\n{key}");
            ImageUploadRow? existing = await context.ImageUploads.SingleOrDefaultAsync(row => row.ScopeHash == scope, cancellationToken);
            if (existing is not null)
            {
                if (existing.Fingerprint != fingerprint)
                {
                    throw Conflict("Idempotency-Key was already used for different image data.");
                }

                return Deserialize<ImageUploadIntent>(existing.Payload);
            }

            ImageVersion version;
            if (versionId is null)
            {
                ImageVersionInput metadata = new(input.Name ?? Path.GetFileNameWithoutExtension(fileName), input.OsFamily ?? "Linux", input.Architecture ?? "x86_64", sha256, inspection.SizeBytes, inspection.VirtualSizeBytes);
                version = NewVersion(metadata, fileName);
                await InsertVersionAsync(context, version, current, correlation, cancellationToken);
            }
            else
            {
                RequireImage(current, "images.upload", versionId, nodeName);
                version = await FindVersionAsync(context, versionId, cancellationToken) ?? throw Missing();
                Revision(input.VersionRevision!.Value, version.Revision);
                if (version.Sha256 != sha256 || version.SizeBytes != inspection.SizeBytes || version.VirtualSizeBytes != inspection.VirtualSizeBytes)
                {
                    throw Conflict("The inspected file does not match the selected immutable image version.");
                }
            }

            return await ReserveExistingAsync(context, current, node, agentId, version, fileName, scope, fingerprint, correlation, cancellationToken);
        },
            cancellationToken);
    }

    private async Task<ImageUploadIntent> ReserveExistingAsync(ControlDbContext context, AdminActor current, NodeResource node, string agentId, ImageVersion version, string fileName, string scope, string fingerprint, string correlation, CancellationToken cancellationToken)
    {
        string versionId = version.VersionId;
        if (!version.Enabled)
        {
            throw Conflict("The image version is disabled.");
        }

        // A second version at the same path would make basename resolution ambiguous.
        List<string> ready = await context.ImageReplicas.AsNoTracking()
            .Where(row => row.NodeId == node.Id && row.AgentId == agentId && row.State == nameof(ImageReplicaStatus.Ready))
            .Select(row => row.Payload)
            .ToListAsync(cancellationToken);
        if (ready.Any(payload => Deserialize<ImageNodeReplica>(payload).FileName == fileName))
        {
            throw Conflict("This file is already registered on this node. Select its existing version or use a new filename.");
        }

        await RequireNoUnresolvedReplicaAttemptAsync(context, versionId, node.Id, cancellationToken);
        await RequireUploadQuotaAsync(context, current.Id, node.Id, version.SizeBytes, cancellationToken, fileName);
        ImageReplicaRow? previousRow = await FindReplicaRowAsync(context, versionId, node.Id, cancellationToken);
        ImageNodeReplica? previous = previousRow is null ? null : Deserialize<ImageNodeReplica>(previousRow.Payload);
        if (previous is { Status: ImageReplicaStatus.Ready })
        {
            throw Conflict("This image version already has an immutable Ready replica on this node.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ImageUploadIntent intent = new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), versionId, node.Id, node.Name, agentId, current.Id, version.Sha256, version.SizeBytes, version.VirtualSizeBytes, ImageUploadStatus.Pending, 1, now, now)
        {
            ExistingFileName = fileName,
        };
        context.ImageUploads.Add(ToRow(intent, scope, fingerprint));
        await context.SaveChangesAsync(cancellationToken);
        await AuditAsync(context, current, "images.existing.begin", intent.UploadId, correlation, null, intent, cancellationToken, node.Name);
        return intent;
    }

    private sealed record ImageRegistrationFingerprintPayload(
        ImagePathRegistrationInput Input,
        string AgentId,
        string FileName,
        string Sha256,
        long SizeBytes,
        long VirtualSizeBytes);
}

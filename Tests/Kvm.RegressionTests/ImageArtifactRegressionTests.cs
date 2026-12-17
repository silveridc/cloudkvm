extern alias ClusterApp;

using ClusterApp::Cluster.Images;
using Control.Controllers;
using Control.Data.Context;
using Control.Images;
using Control.Interface;
using Control.Model.Options;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;

public static class ImageArtifactRegressionTests
{
    private const string _password = "Image-regression-password-22cd";
    private static readonly string _sha256 = new('a', 64);

    public static async Task RunImageArtifactRegressionTestsAsync()
    {
        VerifyPrimitiveHeaders();
        VerifySandboxOptions();
        VerifySandboxCommand();
        await DatabaseFixture.RunAsync("immutable image artifacts", RunDatabaseAsync, control: true);
        Console.WriteLine("SKIP image sandbox/live upload: this suite does not invoke qemu-img, bubblewrap, host storage or HTTP/gRPC sockets.");
    }

    private static void VerifyPrimitiveHeaders()
    {
        Type validatorType = typeof(ImageTransferService).Assembly.GetType("Cluster.Images.ImageArtifactValidator", true)!;
        object validator = Activator.CreateInstance(validatorType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [new ImageTransferOptions()], null)
            ?? throw new InvalidOperationException("The primitive image validator could not be constructed.");
        MethodInfo inspect = validatorType.GetMethod("InspectHeader", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The primitive image validator entry was not found.");
        byte[] accepted = Header();
        Assert(Inspect(inspect, validator, accepted, 2048) == 1073741824, "A bounded standalone qcow2 v3 primitive header must preserve its declared virtual size.");
        byte[] version2 = (byte[])accepted.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(version2.AsSpan(4), 2);
        Assert(Inspect(inspect, validator, version2, 2048) == 1073741824, "A bounded standalone qcow2 v2 primitive header remains supported.");
        foreach ((int offset, int width, ulong value) in new (int, int, ulong)[]
        {
            (0, 4, 0),
            (4, 4, 1),
            (8, 8, 512),
            (16, 4, 8),
            (20, 4, 8),
            (20, 4, 22),
            (24, 8, 0),
            (24, 8, (16UL * 1024 * 1024 * 1024 * 1024) + 1),
            (32, 4, 1),
            (36, 4, 0),
            (40, 8, 513),
            (40, 8, ulong.MaxValue),
            (48, 8, 2048),
            (56, 4, uint.MaxValue),
            (60, 4, 1),
            (64, 8, 512),
            (72, 8, 4),
            (72, 8, 1UL << 63),
            (80, 8, 1),
            (88, 8, 1),
            (96, 4, 5),
            (100, 4, 112),
        })
        {
            byte[] rejected = (byte[])accepted.Clone();
            if (width == 4)
            {
                BinaryPrimitives.WriteUInt32BigEndian(rejected.AsSpan(offset), checked((uint)value));
            }
            else
            {
                BinaryPrimitives.WriteUInt64BigEndian(rejected.AsSpan(offset), value);
            }

            ExpectHeaderFailure(inspect, validator, rejected, 2048);
        }

        ExpectHeaderFailure(inspect, validator, accepted, 511);
        Console.WriteLine("PASS images: primitive qcow2 v2/v3 validation rejects backing files, encryption, snapshots, external/unsupported feature bits and invalid metadata boundaries before tools");
    }

    private static byte[] Header()
    {
        byte[] header = new byte[104];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x514649fb);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), 9);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(24), 1073741824);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(36), 1);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(40), 512);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(48), 1024);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(96), 4);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(100), 104);
        return header;
    }

    private static long Inspect(MethodInfo method, object validator, byte[] header, long physicalSize)
    {
        return (long)(method.Invoke(validator, [header, physicalSize]) ?? throw new InvalidOperationException("No primitive validation result was returned."));
    }

    private static void ExpectHeaderFailure(MethodInfo method, object validator, byte[] header, long physicalSize)
    {
        try
        {
            Inspect(method, validator, header, physicalSize);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("An unsafe primitive qcow2 header was not rejected.");
    }

    private static void VerifySandboxOptions()
    {
        string directory = Path.Combine(Path.GetTempPath(), "kvm-image-options-only");
        foreach (ImageTransferOptions invalid in new ImageTransferOptions[]
        {
            new() { ImageDirectory = directory, SandboxUid = 0 },
            new() { ImageDirectory = directory, SandboxGid = 0 },
            new() { ImageDirectory = directory, MaximumConcurrentTransfers = 3 },
            new() { ImageDirectory = directory, MaximumPhysicalBytes = 103 },
            new() { ImageDirectory = directory, MaximumVirtualBytes = 511 },
            new() { ImageDirectory = directory, MaximumToolOutputBytes = 4095 },
            new() { ImageDirectory = directory, BubblewrapPath = "bwrap" },
            new() { ImageDirectory = directory, ValidationTimeoutSeconds = 181 },
        })
        {
            try
            {
                using ImageTransferService service = new(null!, Options.Create(invalid), () => Guid.Empty.ToString("D"));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            throw new InvalidOperationException("Unsafe image sandbox options must be rejected without initializing storage or executing a tool.");
        }

        Console.WriteLine("PASS images: unsafe root sandbox identity, unbounded quotas/time/output and relative executable paths fail configuration admission");
    }

    private static void VerifySandboxCommand()
    {
        Type validatorType = typeof(ImageTransferService).Assembly.GetType("Cluster.Images.ImageArtifactValidator", true)!;
        ImageTransferOptions options = new()
        {
            SandboxMemoryBytes = 134217728,
            SandboxProcessLimit = 12,
            SandboxCpuSeconds = 45,
            SandboxUid = 12345,
            SandboxGid = 23456,
        };
        object validator = Activator.CreateInstance(validatorType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [options], null)
            ?? throw new InvalidOperationException("The image sandbox command fixture could not be constructed.");
        MethodInfo create = validatorType.GetMethod("CreateStartInfo", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The actual image sandbox command factory was not found.");
        string path = "/private fixture/images/a 'quoted' image.qcow2";
        foreach (string operation in new[] { "info", "check" })
        {
            ProcessStartInfo start = (ProcessStartInfo)(create.Invoke(validator, [path, operation])
                ?? throw new InvalidOperationException("No image sandbox command was returned."));
            string[] expected =
            [
                "--as=134217728", "--cpu=45", "--fsize=0", "--nofile=64", "--core=0", "--", "/usr/bin/bwrap",
                "--unshare-all", "--unshare-user", "--die-with-parent", "--new-session", "--clearenv", "--cap-drop", "ALL",
                "--disable-userns", "--assert-userns-disabled", "--uid", "12345", "--gid", "23456",
                "--ro-bind", "/usr", "/usr", "--ro-bind-try", "/lib", "/lib", "--ro-bind-try", "/lib64", "/lib64",
                "--dir", "/input", "--ro-bind", path, "/input/image.qcow2", "--proc", "/proc", "--dev", "/dev",
                "--tmpfs", "/tmp", "--chdir", "/input", "--setenv", "LANG", "C", "--", "/usr/bin/prlimit", "--nproc=12", "--", "/usr/bin/qemu-img",
                operation, "--output=json", "-f", "qcow2", "/input/image.qcow2",
            ];
            Assert(start.ArgumentList.SequenceEqual(expected), "The actual info/check command must create its user namespace before applying NPROC under the sandbox UID, preserving every QEMU resource, isolation and read-only constraint.");
            Assert(start.FileName == options.PrlimitPath && !start.UseShellExecute && start.Arguments.Length == 0 && start.WorkingDirectory == "/", "Image validation must use exact argv through prlimit without a shell or inherited working directory.");
            Assert(start.RedirectStandardOutput && start.RedirectStandardError && start.CreateNoWindow, "Both isolated validator output streams must remain observable and bounded.");
            Assert(start.Environment.Count == 1 && start.Environment.TryGetValue("LANG", out string? language) && language == "C", "The validator must clear inherited credentials, paths and proxy environment.");
        }

        Console.WriteLine("PASS images: actual info/check argv applies NPROC after UID/namespace isolation and before QEMU, retaining all limits and denying nested namespaces, capabilities, writes and shell interpolation");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ControlDatabase sql = fixture.Control;
        AccessStore access = new(sql, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminActor admin = (await access.LoginAsync("root", _password, "image-root") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
        ResourceStore resources = new(sql, protection, Options.Create(new ClustersOptions()));
        await resources.InitializeAsync();
        NodeResource node = await resources.SaveNodeAsync(null, new NodeInput("image-node", "Image test node", "https://127.0.0.1:1", null, null, true, false, false, "image-test-rpc-token"), admin, "image-node-create", CancellationToken.None);
        string agentId = Guid.NewGuid().ToString("D");
        node = await resources.BindAgentAsync(node.Id, node.Revision, agentId, admin, "image-agent-bind", CancellationToken.None);
        ImageArtifactStore store = new(sql, access, resources, Options.Create(new ImageArtifactOptions()));
        await store.InitializeAsync();
        await store.InitializeAsync();
        ControlDatabase secondSql = new(fixture.ConnectionString);
        AccessStore secondAccess = new(secondSql, Options.Create(new AccessOptions()));
        ResourceStore secondResources = new(secondSql, protection, Options.Create(new ClustersOptions()));
        ImageArtifactStore second = new(secondSql, secondAccess, secondResources, Options.Create(new ImageArtifactOptions()));
        await second.InitializeAsync();
        ImageVersion first = await store.CreateVersionAsync(VersionInput("First image"), admin, "image-version-create");
        ImageVersion other = await store.CreateVersionAsync(VersionInput("Other image"), admin, "image-other-create");
        Assert(first.FileName == $"img_{first.VersionId}.qcow2" && first.FileName.Length <= 63 && first.Status == ImageVersionStatus.Registered, "New versions must have a bounded immutable server filename and remain unverified until a node publication receipt.");
        ImageUploadInput input = new(first.VersionId, node.Name, first.Revision);
        ImageUploadIntent[] identical = await Task.WhenAll(store.CreateUploadAsync(input, "same-key", admin, "image-upload-a"), second.CreateUploadAsync(input, "same-key", admin, "image-upload-b"));
        ImageUploadIntent upload = identical[0];
        Assert(identical[1].UploadId == upload.UploadId && identical[1].AttemptId == upload.AttemptId, "Two Control instances must share exactly one durable upload/attempt for the same actor, node, key and immutable request.");
        await ExpectResourceAsync(() => second.CreateUploadAsync(new ImageUploadInput(other.VersionId, node.Name, other.Revision), "same-key", admin, "image-key-conflict"), 409);
        upload = await store.BeginTransferAsync(upload.UploadId, upload.Revision, admin, "image-begin");
        await ExpectResourceAsync(() => second.BeginTransferAsync(upload.UploadId, upload.Revision, admin, "image-no-replay"), 409);
        upload = await store.MarkUnknownAsync(upload.UploadId, admin, "image-unknown");
        await ExpectResourceAsync(() => second.CreateUploadAsync(new ImageUploadInput(other.VersionId, node.Name, other.Revision), "quota-unknown", admin, "image-quota"), 409);
        await ExpectResourceAsync(() => second.CreateUploadAsync(input, "no-unproven-new-attempt", admin, "image-unresolved"), 409);
        ImageTerminalEvidence failed = Terminal(upload);
        await ExpectResourceAsync(() => store.RecordFailedAsync(upload.UploadId, failed with { PublicationIntent = true }, admin, "image-not-terminal"), 409);
        await ExpectResourceAsync(() => store.RecordFailedAsync(upload.UploadId, failed with { ReservedBytes = 1 }, admin, "image-staging-reserved"), 409);
        upload = await store.RecordFailedAsync(upload.UploadId, failed, admin, "image-proven-terminal");
        Assert(upload.Status == ImageUploadStatus.Failed, "Only a matching terminal unpublished receipt may release unknown upload quota.");
        ImageUploadIntent replacement = await store.CreateUploadAsync(input, "new-fenced-attempt", admin, "image-replacement");
        Assert(replacement.UploadId != upload.UploadId && replacement.AttemptId != upload.AttemptId, "A new upload after proven failure must use distinct durable upload and attempt identities.");
        upload = await store.BeginTransferAsync(replacement.UploadId, replacement.Revision, admin, "image-replacement-begin");
        ImageReplicaEvidence evidence = Evidence(upload, first.FileName);
        await ExpectResourceAsync(() => store.RecordValidatedAsync(upload.UploadId, upload.Revision, evidence with { AttemptId = Guid.NewGuid().ToString("N") }, admin, "image-wrong-attempt"), 409);
        upload = await store.RecordValidatedAsync(upload.UploadId, upload.Revision, evidence, admin, "image-validated");
        await second.InitializeAsync();
        Assert((await second.GetUploadAsync(upload.UploadId, admin)).Status == ImageUploadStatus.Validated, "Initializing another Control instance must not rewrite a live attempt or authorize replay.");
        first = await store.SetEnabledAsync(first.VersionId, new ImageVersionStateInput(false, first.Revision), admin, "image-disable");
        await ExpectResourceAsync(() => store.AuthorizeCommitAsync(upload.UploadId, upload.Revision, admin, "image-disabled-commit"), 409);
        first = await store.SetEnabledAsync(first.VersionId, new ImageVersionStateInput(true, first.Revision), admin, "image-reenable");
        upload = await store.AuthorizeCommitAsync(upload.UploadId, upload.Revision, admin, "image-authorized-commit");
        await ExpectResourceAsync(() => store.RecordPublishedAsync(upload.UploadId, upload.Revision, evidence with { FileIdentity = "different-file-identity" }, admin, "image-identity-replaced"), 409);
        upload = await store.MarkUnknownAsync(upload.UploadId, admin, "image-lost-publication-reply");
        upload = await second.RecordPublishedAsync(upload.UploadId, upload.Revision, evidence, admin, "image-exact-reconciliation");
        Assert(upload.Status == ImageUploadStatus.Ready, "Exact validated identity and durable commit authorization must permit publication receipt reconciliation after a lost reply.");
        ImageUploadIntent repeated = await store.RecordPublishedAsync(upload.UploadId, 1, evidence, admin, "image-publication-idempotence");
        Assert(repeated.Revision == upload.Revision, "A repeated identical Ready receipt must not increment revisions or replace a replica.");
        IReadOnlyList<ImageNodeReplica> replicas = await store.ListReplicasAsync(first.VersionId, admin);
        Assert(replicas.Count == 1 && replicas[0].Status == ImageReplicaStatus.Ready && replicas[0].FileIdentity == evidence.FileIdentity, "Publication must create exactly one identity-bound Ready replica.");
        ImageCreationSource source = await store.ResolveForCreationAsync(first.VersionId, null, node.Id, admin);
        Assert(source.Sha256 == _sha256 && source.AgentId == agentId && source.FileIdentity == evidence.FileIdentity, "Creation resolution must bind immutable image/hash/file/node/agent identity.");
        Assert((await store.ResolveForCreationAsync(null, first.FileName, node.Id, admin)).VersionId == first.VersionId, "Legacy basenames may resolve only through one authorized Ready replica.");
        await ExpectResourceAsync(() => store.ResolveForCreationAsync(null, "unverified.qcow2", node.Id, admin), 409);
        await VerifyAtomicCreationCheckAsync(sql, first, other, node, agentId);
        await VerifyScopedActorAsync(store, second, access, secondAccess, node, first, other, admin);
        await VerifyAuditRollbackAsync(store, sql, first.VersionId, admin);
        await VerifyExistingReadyRecoveryAsync(store, resources, node, sql, admin);
        await VerifyAbortAuditGateAsync(store, sql, node, other, admin);
        await VerifyPathRegistrationAsync(store, second, node, agentId, admin);
        await VerifyNodeReplacementAsync(store, resources, node, first, admin);
        Console.WriteLine($"PASS images MySQL: restart-safe schema, cross-instance idempotence, no replay, unknown quotas, terminal proofs, reauthorization, exact publication reconciliation, immutable replicas, creation gates, scope revocation and transactional audit");
    }

    private static async Task VerifyPathRegistrationAsync(ImageArtifactStore store, ImageArtifactStore second, NodeResource node, string agentId, AdminActor admin)
    {
        InspectImagePathReply inspection = new()
        {
            Directory = "/opt/cloud/templates",
            FileName = "centos-stream-9.qcow2",
            Sha256 = _sha256,
            SizeBytes = 2048,
            VirtualSizeBytes = 1073741824,
            AgentId = agentId,
        };
        ImagePathRegistrationInput input = new(node.Name, $"{inspection.Directory}/{inspection.FileName}");
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input with { Path = "../centos-stream-9.qcow2" }, node.Id, inspection, "path", admin, "outside-root"), 400);
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input, Guid.NewGuid().ToString("N"), inspection, "path", admin, "wrong-node"), 409);
        ImageUploadIntent[] attempts = await Task.WhenAll(
            store.BeginPathRegistrationAsync(input, node.Id, inspection, "path", admin, "path-first"),
            second.BeginPathRegistrationAsync(input, node.Id, inspection, "path", admin, "path-second"));
        ImageUploadIntent attempt = attempts[0];
        Assert(attempt.UploadId == attempts[1].UploadId && attempt.ExistingFileName == inspection.FileName, "Concurrent path requests must reserve a single attempt.");
        ImageVersion version = await store.GetVersionAsync(attempt.VersionId, admin);
        Assert(version.Name == "centos-stream-9" && version.FileName == inspection.FileName && version.Status == ImageVersionStatus.Registered, "Path inspection alone cannot mark an image Ready.");
        int count = (await store.ListVersionsAsync(admin)).Count;
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input, node.Id, inspection, "pending-file", admin, "pending"), 409);
        InspectImagePathReply other = inspection.Clone();
        other.FileName = "other.qcow2";
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input with { Path = other.FileName }, node.Id, other, "over-quota", admin, "rollback"), 409);
        Assert((await store.ListVersionsAsync(admin)).Count == count, "A failed reservation must roll back the new version.");
        InspectImagePathReply changed = inspection.Clone();
        changed.Sha256 = new string('b', 64);
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input, node.Id, changed, "path", admin, "changed"), 409);
        await store.CancelUploadAsync(attempt.UploadId, attempt.Revision, admin, "cancel-path");
        ImagePathRegistrationInput replica = new(node.Name, inspection.FileName, VersionId: version.VersionId, VersionRevision: version.Revision);
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(replica, node.Id, changed, "replica", admin, "mismatch"), 409);
        attempt = await store.BeginPathRegistrationAsync(replica, node.Id, inspection, "replica", admin, "matching");
        attempt = await store.BeginTransferAsync(attempt.UploadId, attempt.Revision, admin, "validate");
        await store.RecordExistingReadyAsync(attempt.UploadId, attempt.Revision, Evidence(attempt, inspection.FileName), admin, "admit");
        ImageUploadIntent retry = await second.BeginPathRegistrationAsync(replica, node.Id, inspection, "replica", admin, "retry");
        Assert(retry.Status == ImageUploadStatus.Ready && retry.UploadId == attempt.UploadId, "A retry after admission must return the original terminal result.");
        await ExpectResourceAsync(() => store.BeginPathRegistrationAsync(input, node.Id, inspection, "duplicate-path", admin, "duplicate"), 409);
        Assert((await store.ListVersionsAsync(admin)).Count == count, "Registering the same Ready file under a different key must not create another version.");
        Console.WriteLine("PASS images MySQL: SSH path inspection, pinned node, cross-instance retries, atomic quota rollback and immutable replica admission");
    }

    private static async Task VerifyAtomicCreationCheckAsync(ControlDatabase sql, ImageVersion version, ImageVersion withoutReplica, NodeResource node, string agentId)
    {
        await using ControlDbContext context = sql.CreateContext();
        await using (IDbContextTransaction snapshot = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead))
        {
            await context.LockAccessAsync();
            await context.LockResourcesAsync();
            await ExpectExceptionAsync<InvalidOperationException>(() => ImageArtifactStore.EnsureCreationImageAsync(context, version.VersionId, version.Sha256, node.Id, agentId));
            await snapshot.RollbackAsync();
        }

        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await context.LockAccessAsync();
        await context.LockResourcesAsync();

        await ImageArtifactStore.EnsureCreationImageAsync(context, version.VersionId, version.Sha256, node.Id, agentId);
        await ExpectResourceAsync(() => ImageArtifactStore.EnsureCreationImageAsync(context, Guid.NewGuid().ToString("N"), version.Sha256, node.Id, agentId), 404);
        await ExpectResourceAsync(() => ImageArtifactStore.EnsureCreationImageAsync(context, withoutReplica.VersionId, withoutReplica.Sha256, node.Id, agentId), 409);
        await ExpectResourceAsync(() => ImageArtifactStore.EnsureCreationImageAsync(context, version.VersionId, new string('b', 64), node.Id, agentId), 409);
        await ExpectResourceAsync(() => ImageArtifactStore.EnsureCreationImageAsync(context, version.VersionId, version.Sha256, node.Id, Guid.NewGuid().ToString("D")), 409);
        await transaction.RollbackAsync();
    }

    private static async Task VerifyScopedActorAsync(ImageArtifactStore store, ImageArtifactStore second, AccessStore access, AccessStore secondAccess, NodeResource node, ImageVersion first, ImageVersion other, AdminActor admin)
    {
        AdminRoleDescriptor role = await access.CreateRoleAsync(new CreateAdminRoleInput("image-uploader", "Image uploader", "Explicit image capabilities", ["images.read", "images.upload", "images.use"]), admin, "image-role");
        AdminUserResponse user = await access.CreateUserAsync(
            new CreateAdminUserInput("image-user", "Image user", "image-regression-password-1", "custom:" + role.Id, true, false, [node.Name.ToUpperInvariant()])
            {
                AllImageVersions = false,
                ImageVersionIds = [first.VersionId, other.VersionId],
            },
            admin,
            "image-user");
        AdminActor actor = await access.GetActorAsync(user.Id) ?? throw new InvalidOperationException("Expected image-scoped actor.");
        Assert((await store.ListVersionsAsync(actor)).Count == 2 && (await store.ListReplicasAsync(first.VersionId, actor)).Count == 1, "Version and replica selectors must intersect explicit object grants and case-insensitive node scope.");
        await ExpectResourceAsync(() => store.CreateUploadAsync(new ImageUploadInput(other.VersionId, "outside-node", other.Revision), "outside", actor, "image-outside-scope"), 403);
        await ExpectResourceAsync(() => store.CreateVersionAsync(VersionInput("Unauthorized directory write"), actor, "image-manage-denied"), 403);
        await ExpectResourceAsync(() => store.BeginExistingRegistrationAsync(new ImageExistingRegistrationInput(other.VersionId, node.Name, other.Revision, "existing.qcow2"), "existing-denied", actor, "image-existing-denied"), 403);
        ImageUploadIntent upload = await store.CreateUploadAsync(new ImageUploadInput(other.VersionId, node.Name, other.Revision), "actor-scope", actor, "image-scoped-upload");
        await ExpectResourceAsync(() => store.GetUploadAsync(upload.UploadId, admin with { Id = "disabled-or-missing-actor" }), 403);
        upload = await store.BeginTransferAsync(upload.UploadId, upload.Revision, actor, "image-scoped-begin");
        upload = await store.RecordValidatedAsync(upload.UploadId, upload.Revision, Evidence(upload, other.FileName), actor, "image-scoped-validated");
        AdminUserResponse revoked = await access.UpdateUserAsync(
            user.Id,
            new UpdateAdminUserInput(user.Revision, user.DisplayName, null, user.Role, true, false, [node.Name])
            {
                AllImageVersions = false,
                ImageVersionIds = [],
            },
            admin,
            "image-revoke-scope");
        Assert(!revoked.AllImageVersions && revoked.ImageVersionIds.Count == 0, "Revoking image scope must persist before the account update reports success.");
        AdminActor current = await secondAccess.GetActorAsync(user.Id) ?? throw new InvalidOperationException("Expected the enabled account after scope revocation.");
        Assert(!current.AllImageVersions && current.ImageVersionIds.Count == 0 && !current.CanImage("images.upload", other.VersionId, node.Name), "An independent account store must read the revoked image scope immediately.");
        await ExpectResourceAsync(() => store.AuthorizeCommitAsync(upload.UploadId, upload.Revision, actor, "image-revoked-commit"), 403);
        await ExpectResourceAsync(() => second.AuthorizeCommitAsync(upload.UploadId, upload.Revision, actor, "image-revoked-commit-second"), 403);
        ImageUploadIntent unchanged = await second.GetUploadAsync(upload.UploadId, admin);
        Assert(unchanged.Status == ImageUploadStatus.Validated && unchanged.Revision == upload.Revision, "Denied commits must preserve the validated upload and its revision across Control instances.");
        Assert((await store.ListVersionsAsync(actor)).Count == 0, "An old actor snapshot must immediately lose revoked image selectors.");
        Assert((await second.ListVersionsAsync(actor)).Count == 0, "Another Control instance must also deny revoked selectors from an old actor snapshot.");
        await ExpectResourceAsync(() => store.ResolveForCreationAsync(first.VersionId, null, node.Id, actor), 403);
        await ExpectResourceAsync(() => second.ResolveForCreationAsync(first.VersionId, null, node.Id, actor), 403);
        upload = await store.MarkUnknownAsync(upload.UploadId, actor, "image-preserve-revoked-outcome");
        Assert(upload.Status == ImageUploadStatus.Unknown, "Revocation must not erase a real indeterminate transfer or release its reservation.");
        upload = await store.RecordFailedAsync(upload.UploadId, Terminal(upload), actor, "image-revoked-terminal-proof");
        Assert(upload.Status == ImageUploadStatus.Failed, "Trusted terminal node evidence must remain recordable after actor revocation.");
    }

    private static async Task VerifyAuditRollbackAsync(ImageArtifactStore store, ControlDatabase sql, string versionId, AdminActor admin)
    {
        ImageVersion before = await store.GetVersionAsync(versionId, admin);
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "image_suspended_audit");
        try
        {
            bool failed = false;
            try
            {
                await store.SetEnabledAsync(versionId, new ImageVersionStateInput(false, before.Revision), admin, "image-audit-failure");
            }
            catch (Exception exception) when (TestSql.ContainsDatabaseException(exception))
            {
                failed = true;
            }

            Assert(failed, "An unavailable transactional audit sink must prevent image state changes.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "image_suspended_audit", "audit_events");
        }

        ImageVersion after = await store.GetVersionAsync(versionId, admin);
        Assert(after.Enabled == before.Enabled && after.Revision == before.Revision, "Image status and revision must roll back together with failed audit persistence.");
    }

    private static async Task VerifyExistingReadyRecoveryAsync(ImageArtifactStore store, ResourceStore resources, NodeResource node, ControlDatabase sql, AdminActor admin)
    {
        ImageVersion version = await store.CreateVersionAsync(VersionInput("Existing image recovery"), admin, "existing-recovery-version");
        ImageUploadIntent upload = await store.BeginExistingRegistrationAsync(new ImageExistingRegistrationInput(version.VersionId, node.Name, version.Revision, "existing.qcow2"), "existing-recovery", admin, "existing-recovery-begin");
        upload = await store.BeginTransferAsync(upload.UploadId, upload.Revision, admin, "existing-recovery-start");
        ImageReplicaEvidence evidence = Evidence(upload, "existing.qcow2");
        upload = await store.MarkUnknownAsync(upload.UploadId, admin, "existing-response-lost");
        await ExpectResourceAsync(() => store.RecordPublishedAsync(upload.UploadId, upload.Revision, evidence, admin, "existing-normal-path-still-gated"), 409);
        await ExpectResourceAsync(() => store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, evidence with { FileName = "different.qcow2" }, admin, "existing-wrong-basename"), 409);

        version = await store.SetEnabledAsync(version.VersionId, new ImageVersionStateInput(false, version.Revision), admin, "existing-disable");
        await ExpectResourceAsync(() => store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, evidence, admin, "existing-disabled-recovery"), 409);
        version = await store.SetEnabledAsync(version.VersionId, new ImageVersionStateInput(true, version.Revision), admin, "existing-enable");
        NodeResource currentNode = await resources.GetNodeIdentityAsync(node.Name);
        NodeResource maintenance = await resources.SaveNodeAsync(node.Id, new NodeInput(currentNode.Name, currentNode.DisplayName, currentNode.Address, currentNode.RegionId, currentNode.GroupId, true, true, currentNode.AllowSelfSignedCertificate, null, currentNode.Revision), admin, "existing-maintenance", default);
        await ExpectResourceAsync(() => store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, evidence, admin, "existing-maintenance-recovery"), 409);
        await resources.SaveNodeAsync(node.Id, new NodeInput(maintenance.Name, maintenance.DisplayName, maintenance.Address, maintenance.RegionId, maintenance.GroupId, true, false, maintenance.AllowSelfSignedCertificate, null, maintenance.Revision), admin, "existing-maintenance-end", default);

        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "existing_suspended_audit");
        try
        {
            await ExpectExceptionAsync<DbException>(() => store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, evidence, admin, "existing-audit-failure"));
            Assert((await store.GetUploadAsync(upload.UploadId, admin)).Revision == upload.Revision && (await store.ListReplicasAsync(version.VersionId, admin)).Count == 0, "Failed admission audit must roll back the evidence, replica and upload state together.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "existing_suspended_audit", "audit_events");
        }

        ImageUploadIntent ready = await store.RecordExistingReadyAsync(upload.UploadId, upload.Revision, evidence, admin, "existing-recovered");
        Assert(ready.Status == ImageUploadStatus.Ready && (await store.ListReplicasAsync(version.VersionId, admin)).Single().FileName == "existing.qcow2", "A matching Ready receipt must atomically recover registration before any prior Control admission evidence.");
        Assert((await store.RecordExistingReadyAsync(upload.UploadId, 1, evidence, admin, "existing-recovery-repeat")).Revision == ready.Revision, "Identical existing-file admission must be idempotent.");
        await ExpectResourceAsync(() => store.RecordExistingReadyAsync(upload.UploadId, ready.Revision, evidence with { FileIdentity = "replaced-identity" }, admin, "existing-replaced-file"), 409);

        ImageVersion streamedVersion = await store.CreateVersionAsync(VersionInput("Stream admission remains strict"), admin, "stream-strict-version");
        ImageUploadIntent streamed = await store.CreateUploadAsync(new ImageUploadInput(streamedVersion.VersionId, node.Name, streamedVersion.Revision), "stream-strict", admin, "stream-strict-begin");
        streamed = await store.BeginTransferAsync(streamed.UploadId, streamed.Revision, admin, "stream-strict-start");
        streamed = await store.MarkUnknownAsync(streamed.UploadId, admin, "stream-strict-unknown");
        ImageReplicaEvidence streamedEvidence = Evidence(streamed, streamedVersion.FileName);
        await ExpectResourceAsync(() => store.RecordExistingReadyAsync(streamed.UploadId, streamed.Revision, streamedEvidence, admin, "stream-no-existing-bypass"), 403);
        await ExpectResourceAsync(() => store.RecordPublishedAsync(streamed.UploadId, streamed.Revision, streamedEvidence, admin, "stream-no-commit-bypass"), 409);
        await store.RecordFailedAsync(streamed.UploadId, Terminal(streamed), admin, "stream-strict-cleanup");
    }

    private static async Task VerifyAbortAuditGateAsync(ImageArtifactStore store, ControlDatabase sql, NodeResource node, ImageVersion version, AdminActor admin)
    {
        ImageUploadIntent upload = await store.CreateUploadAsync(new ImageUploadInput(version.VersionId, node.Name, version.Revision), "abort-audit", admin, "abort-audit-create");
        upload = await store.BeginTransferAsync(upload.UploadId, upload.Revision, admin, "abort-audit-begin");
        DefaultHttpContext http = new();
        MethodInfo setActor = typeof(AdminIdentity).GetMethod("Set", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Missing identity fixture hook.");
        setActor.Invoke(null, [http, admin, null, null, null]);
        AbortInvoker invoker = new(upload);
        AbortFactory factory = new(invoker);
        ResourceStore resources = new(sql, new EphemeralDataProtectionProvider(), Options.Create(new ClustersOptions()));
        ImageManagementService imageService = new(store, resources, factory, NullLogger<ImageManagementService>.Instance);
        ImagesController controller = new(imageService) { ControllerContext = new ControllerContext { HttpContext = http } };
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "abort_suspended_audit");
        try
        {
            await ExpectExceptionAsync<DbException>(() => controller.AbortUpload(upload.UploadId, new ImageRevisionInput(upload.Revision), default));
            Assert(invoker.AbortCalls == 0, "Abort must not send a host mutation RPC when the transactional start audit fails.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "abort_suspended_audit", "audit_events");
        }

        ImageUploadIntent unchanged = await store.GetUploadAsync(upload.UploadId, admin);
        Assert(unchanged.Status == upload.Status && unchanged.Revision == upload.Revision, "Failed abort authorization must leave the charged upload and revision unchanged.");
        await controller.AbortUpload(upload.UploadId, new ImageRevisionInput(upload.Revision), default);
        Assert(invoker.AbortCalls == 1 && (await store.GetUploadAsync(upload.UploadId, admin)).Status == ImageUploadStatus.Failed, "Only a committed start audit followed by exact terminal cleanup proof may release the upload.");
    }

    private static async Task VerifyNodeReplacementAsync(ImageArtifactStore store, ResourceStore resources, NodeResource node, ImageVersion version, AdminActor admin)
    {
        NodeResource current = await resources.GetNodeIdentityAsync(node.Name);
        await ExpectResourceAsync(() => resources.BindAgentAsync(node.Id, current.Revision, Guid.NewGuid().ToString("D"), admin, "image-agent-replacement", CancellationToken.None), 409);
        NodeResource unchanged = await resources.GetNodeIdentityAsync(node.Name);
        Assert(unchanged.AgentId == current.AgentId && unchanged.Revision == current.Revision, "The initial binding endpoint must not silently replace a trusted agent or change its revision.");
        Assert((await store.ListReplicasAsync(version.VersionId, admin)).Single().Status == ImageReplicaStatus.Ready, "Refusing an unsupported replacement must leave the original immutable replica intact.");
        Assert((await store.ResolveForCreationAsync(version.VersionId, null, node.Id, admin)).AgentId == current.AgentId, "Creation must remain pinned to the unchanged confirmed agent.");
    }

    private static ImageVersionInput VersionInput(string name)
    {
        return new(name, "linux", "x86_64", _sha256, 4096, 1073741824);
    }

    private static ImageReplicaEvidence Evidence(ImageUploadIntent upload, string fileName)
    {
        // These synthetic receipts exercise the Control store boundary, not actual host validation.
        return new(upload.UploadId, upload.AttemptId, upload.VersionId, upload.AgentId, fileName, upload.Sha256, upload.SizeBytes, upload.VirtualSizeBytes, "synthetic-immutable-file-identity", "qcow2-strict-v1");
    }

    private static ImageTerminalEvidence Terminal(ImageUploadIntent upload)
    {
        return new(upload.UploadId, upload.AttemptId, upload.VersionId, upload.AgentId, upload.Sha256, upload.SizeBytes, false, 0);
    }

    private static async Task ExpectResourceAsync(Func<Task> action, int status)
    {
        try
        {
            await action();
        }
        catch (ResourceException exception) when (exception.StatusCode == status)
        {
            return;
        }

        throw new InvalidOperationException($"Expected image HTTP-equivalent status {status}.");
    }

    private static async Task ExpectExceptionAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception exception) when (typeof(TException) == typeof(DbException) && TestSql.ContainsDatabaseException(exception))
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private sealed class AbortFactory(AbortInvoker invoker) : IClusterClientFactory
    {
        public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? client)
        {
            throw new InvalidOperationException("Image abort must use the identity-pinned client factory.");
        }

        public bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? client)
        {
            client = new ClusterAgent.ClusterAgentClient(invoker);
            return true;
        }
    }

    private sealed class AbortInvoker(ImageUploadIntent upload) : CallInvoker
    {
        public int AbortCalls { get; private set; }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            Assert(method.Name == "AbortImageTransfer" && request is ImageTransferReceiptRequest, "The abort controller must send only the intended cleanup RPC.");
            ImageTransferReceiptRequest abort = (ImageTransferReceiptRequest)(object)request!;
            Assert(abort.Metadata is not null && abort.Metadata.UploadId == upload.UploadId && abort.Metadata.AttemptId == upload.AttemptId && abort.Metadata.VersionId == upload.VersionId && abort.Metadata.ExpectedAgentId == upload.AgentId, "Absent-attempt fencing must carry the immutable upload metadata.");
            Assert(abort.UploadId == upload.UploadId && abort.ExpectedAgentId == upload.AgentId && !abort.HasExistingFileName, "An uploaded-image abort must remain pinned and must not masquerade as existing-file registration.");
            AbortCalls++;
            ImageTransferReceiptReply receipt = new()
            {
                UploadId = upload.UploadId,
                AttemptId = upload.AttemptId,
                VersionId = upload.VersionId,
                AgentId = upload.AgentId,
                Sha256 = upload.Sha256,
                PhysicalSizeBytes = upload.SizeBytes,
                State = "Failed",
                PublicationIntent = false,
                ReservedBytes = 0,
            };
            return new AsyncUnaryCall<TResponse>(Task.FromResult((TResponse)(object)receipt), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

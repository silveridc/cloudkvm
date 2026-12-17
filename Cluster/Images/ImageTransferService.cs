using Cluster.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Cluster.Images;

// Singleton
// A node-local lease prevents two processes sharing these paths from publishing concurrently.
public sealed class ImageTransferService : IDisposable
{
    public const int MaximumChunkBytes = 256 * 1024;

    private readonly ImageReceiptStore _store;
    private readonly ImageTransferOptions _options;
    private readonly Func<string> _agentIdProvider;
    private readonly Action<string> _flushDirectory;
    private readonly ImageArtifactValidator _validator;
    private readonly SemaphoreSlim _inspectionGate = new(1, 1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _sessions = new(StringComparer.Ordinal);
    private readonly string _imageDirectory;
    private readonly string _stagingDirectory;
    private FileStream? _lease;
    private bool _initialized;

    public ImageTransferService(ImageReceiptStore store, IOptions<ImageTransferOptions> options, Func<string> agentIdProvider)
        : this(store, options, agentIdProvider, ImageFileDurability.FlushDirectory)
    {
    }

    internal ImageTransferService(ImageReceiptStore store, IOptions<ImageTransferOptions> options, Func<string> agentIdProvider, Action<string> flushDirectory)
    {
        _store = store;
        _options = options.Value;
        _options.Validate();
        _agentIdProvider = agentIdProvider;
        _flushDirectory = flushDirectory;
        _validator = new ImageArtifactValidator(_options);
        _imageDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_options.ImageDirectory));
        string parent = Path.GetDirectoryName(_imageDirectory) ?? throw new InvalidOperationException("Image storage cannot be a filesystem root.");
        _stagingDirectory = Path.Combine(parent, $".{Path.GetFileName(_imageDirectory)}-staging");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            ValidateAgent(AgentId());
            EnsureRoot(_imageDirectory);
            EnsureRoot(_stagingDirectory, true);
            string leasePath = Path.Combine(_stagingDirectory, ".transfer-lock");
            if (File.Exists(leasePath))
            {
                AdoptionFileIdentity.Read(leasePath);
            }

            _lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                await _store.InitializeAsync(cancellationToken);
                _initialized = true;
            }
            catch
            {
                _lease.Dispose();
                _lease = null;
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ImageTransferReceipt> BeginAsync(ImageUploadMetadata metadata, CancellationToken cancellationToken = default)
    {
        ImageUploadMetadata normalized = Normalize(metadata);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireInitialized();
            ValidateAgent(normalized.ExpectedAgentId);
            await _store.ExpireAsync(_options, cancellationToken);
            ImageTransferReceipt? previous = await _store.GetAsync(normalized.UploadId, cancellationToken);
            ImageTransferReceipt proposed = CreateReceipt(normalized, ServerFileName(normalized.VersionId), false);
            if (previous is not null)
            {
                return MatchPrevious(previous, proposed);
            }

            CheckFreeSpace(normalized.PhysicalSizeBytes);
            (ImageTransferReceipt receipt, bool created) = await _store.ReserveAsync(proposed, _options, cancellationToken);
            if (!created)
            {
                return MatchPrevious(receipt, proposed);
            }

            try
            {
                EnsureRoots();
                string path = StagingPath(receipt);
                await using (FileStream file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    if (OperatingSystem.IsLinux())
                    {
                        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }

                    await file.FlushAsync(cancellationToken);
                    file.Flush(true);
                }

                string identity = AdoptionFileIdentity.Read(path);
                receipt = await _store.SaveAsync(receipt with { FileIdentity = identity }, cancellationToken);
                _sessions.TryAdd(receipt.UploadId, 0);
                return receipt;
            }
            catch
            {
                await MarkUnknownAsync(receipt);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ImageTransferReceipt> WriteChunkAsync(string uploadId, long offset, ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ImageTransferReceipt receipt = await RequireSessionAsync(uploadId, ImageTransferState.Receiving, cancellationToken);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            TimeSpan remaining = receipt.CreatedAt.AddSeconds(_options.OverallTimeoutSeconds) - DateTimeOffset.UtcNow;
            TimeSpan idle = TimeSpan.FromSeconds(_options.IdleTimeoutSeconds);
            timeout.CancelAfter(remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining < idle ? remaining : idle);
            try
            {
                if (chunk.Length is < 1 or > MaximumChunkBytes || offset < 0)
                {
                    throw new ArgumentException("Image chunks must contain 1-262144 bytes and a non-negative offset.");
                }

                if (offset != receipt.BytesWritten || chunk.Length > receipt.PhysicalSizeBytes - offset)
                {
                    throw new InvalidOperationException("Image chunks must be contiguous and cannot exceed the approved physical size.");
                }

                EnsureRoots();
                CheckFreeSpace(chunk.Length);
                string path = StagingPath(receipt);
                if (receipt.FileIdentity != AdoptionFileIdentity.Read(path))
                {
                    throw new InvalidOperationException("The staging file identity changed.");
                }

                await using (FileStream file = new(path, FileMode.Open, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    if (file.Length != offset)
                    {
                        throw new InvalidOperationException("The staged byte length no longer matches its durable receipt.");
                    }

                    file.Position = offset;
                    await file.WriteAsync(chunk, timeout.Token);
                    await file.FlushAsync(timeout.Token);
                    file.Flush(true);
                }

                if (receipt.FileIdentity != AdoptionFileIdentity.Read(path))
                {
                    throw new InvalidOperationException("The staging file changed during the write.");
                }

                return await _store.SaveAsync(receipt with { BytesWritten = checked(offset + chunk.Length) }, timeout.Token);
            }
            catch
            {
                await MarkUnknownAsync(receipt);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ImageTransferReceipt> ValidateAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        ImageTransferReceipt receipt;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            receipt = await RequireSessionAsync(uploadId, ImageTransferState.Receiving, cancellationToken);
            try
            {
                if (receipt.BytesWritten != receipt.PhysicalSizeBytes)
                {
                    throw new InvalidOperationException("The complete approved image must be received before validation.");
                }

                receipt = await _store.SaveAsync(receipt with { State = ImageTransferState.Validating }, cancellationToken);
            }
            catch
            {
                await MarkUnknownAsync(receipt);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            EnsureRoots();
            string path = StagingPath(receipt);
            if (receipt.FileIdentity != AdoptionFileIdentity.Read(path))
            {
                throw new InvalidOperationException("The sealed staging file identity no longer matches.");
            }

            if (OperatingSystem.IsLinux())
            {
                // Private staging prevents discovery; the isolated unprivileged tool can read its read-only bind mount.
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            (string identity, long virtualSize) = await _validator.ValidateAsync(path, receipt, cancellationToken);
            if (!ImageFileDurability.MatchesOriginalFile(path, receipt.FileIdentity)
                || (receipt.VirtualSizeBytes.HasValue && receipt.VirtualSizeBytes.Value != virtualSize))
            {
                throw new InvalidOperationException("The staged image does not match its immutable identity or virtual size.");
            }

            await _gate.WaitAsync(cancellationToken);
            try
            {
                CheckOverallDeadline(receipt);
                ValidateAgent(receipt.AgentId);
                return await _store.SaveAsync(
                    receipt with
                    {
                        State = ImageTransferState.Validated,
                        FileIdentity = identity,
                        VirtualSizeBytes = virtualSize,
                        ValidationVersion = ImageArtifactValidator.ValidationVersion,
                    },
                    cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
            await MarkUnknownAsync(receipt);
            throw;
        }
    }

    public async Task<ImageTransferReceipt> CommitAsync(string uploadId, string expectedAgentId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireInitialized();
            ValidateAgent(expectedAgentId);
            ImageTransferReceipt current = await RequiredReceiptAsync(uploadId, cancellationToken);
            if (current.State == ImageTransferState.Ready)
            {
                ValidateReceiptAgent(current, expectedAgentId);
                await _validator.VerifyAsync(PublishedPath(current), current, cancellationToken);
                return current;
            }

            ImageTransferReceipt receipt = await RequireSessionAsync(uploadId, ImageTransferState.Validated, cancellationToken);
            ValidateReceiptAgent(receipt, expectedAgentId);
            try
            {
                EnsureRoots();
                string source = StagingPath(receipt);
                string destination = PublishedPath(receipt);
                await _validator.VerifyAsync(source, receipt, cancellationToken);
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    throw new InvalidOperationException("The server-selected image destination already exists and will not be overwritten.");
                }

                receipt = await _store.SaveAsync(receipt with { State = ImageTransferState.Publishing, PublicationIntent = true }, cancellationToken);

                // File.Move without overwrite fails on collisions. A cross-device destination is rejected by the device identity check.
                EnsureSameDevice(source, _imageDirectory);
                File.Move(source, destination, false);
                FlushDirectory(_stagingDirectory);
                FlushDirectory(_imageDirectory);
                EnsureRoots();
                await _validator.VerifyAsync(destination, receipt, cancellationToken);
                receipt = await _store.SaveAsync(receipt with { State = ImageTransferState.Ready, ReservedBytes = 0 }, cancellationToken);
                _sessions.TryRemove(receipt.UploadId, out _);
                return receipt;
            }
            catch
            {
                await MarkUnknownAsync(receipt);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ImageTransferReceipt?> GetReceiptAsync(string uploadId, CancellationToken cancellationToken = default)
    {
        RequireInitialized();
        ImageTransferReceipt? receipt = await _store.GetAsync(NormalizeId(uploadId), cancellationToken);
        if (receipt is not null)
        {
            ValidateReceiptAgent(receipt, AgentId());
        }

        return receipt;
    }

    public async Task<ImageTransferReceipt?> GetReceiptAsync(string uploadId, string expectedAgentId, CancellationToken cancellationToken = default)
    {
        ValidateAgent(expectedAgentId);
        return await GetReceiptAsync(uploadId, cancellationToken);
    }

    public async Task<ImageTransferReceipt> VerifyReplicaAsync(string versionId, string expectedAgentId, string sha256, string fileName, CancellationToken cancellationToken = default)
    {
        RequireInitialized();
        ValidateAgent(expectedAgentId);
        string version = NormalizeId(versionId);
        ImageTransferReceipt receipt = await _store.FindVersionAsync(version, cancellationToken)
            ?? throw new InvalidOperationException("The requested image version has no durable validation receipt.");
        ValidateReceiptAgent(receipt, expectedAgentId);
        if (receipt.State != ImageTransferState.Ready || receipt.Sha256 != NormalizeHash(sha256) || receipt.FileName != fileName
            || receipt.ValidationVersion != ImageArtifactValidator.ValidationVersion)
        {
            throw new InvalidOperationException("The image version is not a matching approved ready replica.");
        }

        EnsureRoots();
        await _validator.VerifyAsync(PublishedPath(receipt), receipt, cancellationToken);
        return receipt;
    }

    public async Task<ImageTransferReceipt> ReconcileAsync(string uploadId, string expectedAgentId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireInitialized();
            ValidateAgent(expectedAgentId);
            ImageTransferReceipt receipt = await RequiredReceiptAsync(uploadId, cancellationToken);
            ValidateReceiptAgent(receipt, expectedAgentId);
            if (receipt.State == ImageTransferState.Ready)
            {
                await _validator.VerifyAsync(PublishedPath(receipt), receipt, cancellationToken);
                return receipt;
            }

            if (receipt.State != ImageTransferState.Unknown || !receipt.PublicationIntent || receipt.FileIdentity.Length == 0
                || receipt.ValidationVersion != ImageArtifactValidator.ValidationVersion || !receipt.VirtualSizeBytes.HasValue)
            {
                throw new InvalidOperationException("Only an unknown publication with a durable validated intent can be explicitly reconciled.");
            }

            // Reconciliation never moves or overwrites anything and never trusts file names alone.
            EnsureRoots();
            await _validator.VerifyAsync(PublishedPath(receipt), receipt, cancellationToken);
            receipt = await CompleteRecoveredPublicationAsync(receipt, cancellationToken);
            _sessions.TryRemove(receipt.UploadId, out _);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ImageTransferReceipt> CompleteRecoveredPublicationAsync(ImageTransferReceipt receipt, CancellationToken cancellationToken)
    {
        if (!receipt.ExistingFile)
        {
            // A preceding rename may have succeeded while either directory fsync failed.
            FlushDirectory(_stagingDirectory);
            FlushDirectory(_imageDirectory);
        }

        return await _store.SaveAsync(receipt with { State = ImageTransferState.Ready, ReservedBytes = 0 }, cancellationToken);
    }

    public async Task<ImageTransferReceipt> AbortAsync(ImageUploadMetadata metadata, string? existingFileName = null, CancellationToken cancellationToken = default)
    {
        ImageUploadMetadata normalized = Normalize(metadata, enforceAdmission: false);
        if (existingFileName is not null)
        {
            ValidateFileName(existingFileName);
        }

        ImageTransferReceipt proposed = CreateReceipt(normalized, existingFileName ?? ServerFileName(normalized.VersionId), existingFileName is not null);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireInitialized();
            ValidateAgent(normalized.ExpectedAgentId);
            ImageTransferReceipt receipt = await _store.GetAsync(normalized.UploadId, cancellationToken)
                ?? await _store.FenceAbsentAsync(proposed with { State = ImageTransferState.Failed, ReservedBytes = 0 }, cancellationToken);
            receipt = MatchPrevious(receipt, proposed);
            ValidateReceiptAgent(receipt, normalized.ExpectedAgentId);
            if (receipt.State == ImageTransferState.Failed)
            {
                return receipt;
            }

            if (receipt.PublicationIntent || receipt.State is ImageTransferState.Publishing or ImageTransferState.Ready or ImageTransferState.Validating)
            {
                throw new InvalidOperationException("An active validation or possible publication cannot be aborted or have its reservation released.");
            }

            if (receipt.State != ImageTransferState.Unknown)
            {
                // Fencing the durable receipt first prevents an in-flight or stale continuation from reaching publication.
                receipt = await _store.SaveAsync(receipt with { State = ImageTransferState.Unknown }, cancellationToken);
            }

            _sessions.TryRemove(receipt.UploadId, out _);
            EnsureRoots();
            if (!receipt.ExistingFile)
            {
                string path = StagingPath(receipt);
                if (File.Exists(path))
                {
                    if (receipt.FileIdentity.Length == 0 || !ImageFileDurability.MatchesOriginalFile(path, receipt.FileIdentity))
                    {
                        throw new InvalidOperationException("The uncommitted staging file cannot be proven to belong to this upload.");
                    }

                    File.Delete(path);
                    FlushDirectory(_stagingDirectory);
                }
            }

            // Existing replicas and possible published files are never deleted by this service.
            return await _store.SaveAsync(receipt with { State = ImageTransferState.Failed, ReservedBytes = 0 }, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Kvm.Protos.InspectImagePathReply> InspectPathAsync(string? path, string expectedAgentId, CancellationToken cancellationToken = default)
    {
        RequireInitialized();
        ValidateAgent(expectedAgentId);
        Kvm.Protos.InspectImagePathReply result = new() { AgentId = expectedAgentId, Directory = _imageDirectory };
        if (path is null)
        {
            return result;
        }

        // Never normalize traversal into an allowed path. Only the exact direct child or its basename is valid.
        string fileName = Path.GetFileName(path);
        ValidateFileName(fileName);
        string fullPath = Path.Combine(_imageDirectory, fileName);
        if ((path != fileName && path != fullPath) || !char.IsAsciiLetterOrDigit(fileName[0]))
        {
            throw new ArgumentException("The image must be directly in the configured template directory.", nameof(path));
        }

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(_options.ValidationTimeoutSeconds));
        await _inspectionGate.WaitAsync(deadline.Token);
        try
        {
            EnsureRoots();
            string before = ImageFileDurability.ReadSealedIdentity(fullPath);
            (result.SizeBytes, result.VirtualSizeBytes, result.Sha256) = await _validator.ReadMetadataAsync(fullPath, null, deadline.Token);
            if (before != ImageFileDurability.ReadSealedIdentity(fullPath))
            {
                throw new InvalidOperationException("The image changed during inspection.");
            }

            ValidateAgent(expectedAgentId);
            result.FileName = fileName;
            return result;
        }
        finally
        {
            _inspectionGate.Release();
        }
    }

    public async Task<ImageTransferReceipt> RegisterExistingAsync(ImageUploadMetadata metadata, string basename, string expectedAgentId, CancellationToken cancellationToken = default)
    {
        ImageUploadMetadata normalized = Normalize(metadata);
        ValidateFileName(basename);
        ImageTransferReceipt receipt;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireInitialized();
            ValidateAgent(expectedAgentId);
            if (expectedAgentId != normalized.ExpectedAgentId)
            {
                throw new InvalidOperationException("The existing image registration targets a different agent.");
            }

            ImageTransferReceipt proposed = CreateReceipt(normalized, basename, true) with { State = ImageTransferState.Validating, ReservedBytes = normalized.PhysicalSizeBytes };
            (ImageTransferReceipt reserved, bool created) = await _store.ReserveAsync(proposed, _options, cancellationToken);
            receipt = reserved;
            if (!created)
            {
                return MatchPrevious(receipt, proposed);
            }
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            EnsureRoots();
            string path = PublishedPath(receipt);
            (string identity, long virtualSize) = await _validator.ValidateAsync(path, receipt, cancellationToken);
            if (receipt.VirtualSizeBytes.HasValue && receipt.VirtualSizeBytes.Value != virtualSize)
            {
                throw new InvalidOperationException("The existing image virtual size does not match its approved metadata.");
            }

            CheckOverallDeadline(receipt);
            ValidateAgent(expectedAgentId);

            // Record identity and validation intent before the separate Ready receipt transaction.
            receipt = await _store.SaveAsync(
                receipt with
                {
                    State = ImageTransferState.Publishing,
                    BytesWritten = receipt.PhysicalSizeBytes,
                    VirtualSizeBytes = virtualSize,
                    FileIdentity = identity,
                    PublicationIntent = true,
                    ValidationVersion = ImageArtifactValidator.ValidationVersion,
                },
                cancellationToken);
            await _validator.VerifyAsync(path, receipt, cancellationToken);
            return await _store.SaveAsync(receipt with { State = ImageTransferState.Ready, ReservedBytes = 0 }, cancellationToken);
        }
        catch
        {
            await MarkUnknownAsync(receipt);
            throw;
        }
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _inspectionGate.Dispose();
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    private ImageUploadMetadata Normalize(ImageUploadMetadata metadata, bool enforceAdmission = true)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        string id = NormalizeId(metadata.UploadId);
        string version = NormalizeId(metadata.VersionId);
        string attempt = NormalizeId(metadata.AttemptId);
        if (metadata.PhysicalSizeBytes < 104 || !metadata.VirtualSizeBytes.HasValue || metadata.VirtualSizeBytes < 1
            || string.IsNullOrWhiteSpace(metadata.ExpectedAgentId) || metadata.ExpectedAgentId.Length > 128
            || (enforceAdmission && (metadata.PhysicalSizeBytes > _options.MaximumPhysicalBytes
                || metadata.VirtualSizeBytes < 512 || metadata.VirtualSizeBytes > _options.MaximumVirtualBytes)))
        {
            throw new ArgumentException("The image metadata is outside the approved size or identity bounds.");
        }

        return metadata with { UploadId = id, VersionId = version, AttemptId = attempt, Sha256 = NormalizeHash(metadata.Sha256) };
    }

    private ImageTransferReceipt CreateReceipt(ImageUploadMetadata metadata, string fileName, bool existing)
    {
        string canonical = JsonSerializer.Serialize(new
        {
            metadata.UploadId,
            metadata.VersionId,
            metadata.ExpectedAgentId,
            metadata.PhysicalSizeBytes,
            metadata.Sha256,
            metadata.AttemptId,
            metadata.VirtualSizeBytes,
            FileName = fileName,
            ExistingFile = existing,
        });
        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new ImageTransferReceipt(
            metadata.UploadId,
            metadata.VersionId,
            metadata.ExpectedAgentId,
            fingerprint,
            ImageTransferState.Receiving,
            fileName,
            metadata.PhysicalSizeBytes,
            metadata.VirtualSizeBytes,
            metadata.Sha256,
            0,
            string.Empty,
            false,
            existing,
            metadata.PhysicalSizeBytes,
            now,
            now,
            AttemptId: metadata.AttemptId);
    }

    private async Task<ImageTransferReceipt> RequireSessionAsync(string uploadId, ImageTransferState state, CancellationToken cancellationToken)
    {
        RequireInitialized();
        ImageTransferReceipt receipt = await RequiredReceiptAsync(uploadId, cancellationToken);
        ValidateReceiptAgent(receipt, AgentId());
        if (!_sessions.ContainsKey(receipt.UploadId) || receipt.State != state)
        {
            throw new InvalidOperationException("An interrupted, unknown or nonmatching image session cannot be resumed.");
        }

        if (DateTimeOffset.UtcNow - receipt.UpdatedAt > TimeSpan.FromSeconds(_options.IdleTimeoutSeconds)
            || DateTimeOffset.UtcNow - receipt.CreatedAt > TimeSpan.FromSeconds(_options.OverallTimeoutSeconds))
        {
            await MarkUnknownAsync(receipt);
            throw new InvalidOperationException("The image transfer session expired and cannot be resumed.");
        }

        return receipt;
    }

    private async Task<ImageTransferReceipt> RequiredReceiptAsync(string uploadId, CancellationToken cancellationToken)
    {
        return await _store.GetAsync(NormalizeId(uploadId), cancellationToken)
            ?? throw new InvalidOperationException("The image upload receipt does not exist.");
    }

    private static ImageTransferReceipt MatchPrevious(ImageTransferReceipt previous, ImageTransferReceipt proposed)
    {
        if (previous.Fingerprint != proposed.Fingerprint)
        {
            throw new InvalidOperationException("The upload or attempt ID is already bound to different image metadata.");
        }

        return previous;
    }

    private async Task MarkUnknownAsync(ImageTransferReceipt receipt)
    {
        _sessions.TryRemove(receipt.UploadId, out _);
        try
        {
            await _store.SaveAsync(receipt with { State = ImageTransferState.Unknown }, CancellationToken.None);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.Common.DbException or DbUpdateException or IOException)
        {
            // Persisted nonterminal states are fail-closed and become Unknown on restart; never claim Ready after an uncertain write.
        }
    }

    private void CheckOverallDeadline(ImageTransferReceipt receipt)
    {
        if (DateTimeOffset.UtcNow - receipt.CreatedAt > TimeSpan.FromSeconds(_options.OverallTimeoutSeconds))
        {
            throw new InvalidOperationException("The image transfer exceeded its overall deadline.");
        }
    }

    private void RequireInitialized()
    {
        if (!_initialized || _lease is null)
        {
            throw new InvalidOperationException("The image transfer service has not been initialized.");
        }
    }

    private string AgentId()
    {
        string identity = _agentIdProvider();
        if (string.IsNullOrWhiteSpace(identity) || identity.Length > 128)
        {
            throw new InvalidOperationException("The stable agent identity is not initialized.");
        }

        return identity;
    }

    private void ValidateAgent(string expected)
    {
        if (!string.Equals(AgentId(), expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The expected stable agent identity does not match this node.");
        }
    }

    private void ValidateReceiptAgent(ImageTransferReceipt receipt, string expected)
    {
        ValidateAgent(expected);
        if (receipt.AgentId != expected)
        {
            throw new InvalidOperationException("The durable image receipt belongs to a different agent identity.");
        }
    }

    private static string NormalizeId(string id)
    {
        if (!Guid.TryParse(id, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new ArgumentException("Image upload, attempt and version identifiers must be nonempty UUIDs.");
        }

        return parsed.ToString("N");
    }

    private static string NormalizeHash(string hash)
    {
        if (hash is null || hash.Length != 64 || hash.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("An approved SHA-256 must contain exactly 64 hexadecimal characters.");
        }

        return hash.ToLowerInvariant();
    }

    private static string ServerFileName(string versionId)
    {
        return $"img_{NormalizeId(versionId)}.qcow2";
    }

    private static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || fileName.Length > 63 || !fileName.EndsWith(".qcow2", StringComparison.Ordinal)
            || fileName[0] == '.' || fileName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))
            || fileName.Contains("..", StringComparison.Ordinal) || Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException("Only a restricted qcow2 basename within the configured image root is accepted.");
        }
    }

    private string StagingPath(ImageTransferReceipt receipt)
    {
        return Path.Combine(_stagingDirectory, $"{NormalizeId(receipt.UploadId)}.part");
    }

    private string PublishedPath(ImageTransferReceipt receipt)
    {
        ValidateFileName(receipt.FileName);
        return Path.Combine(_imageDirectory, receipt.FileName);
    }

    private void CheckFreeSpace(long nextBytes)
    {
        DriveInfo drive = new(Path.GetPathRoot(_stagingDirectory)!);

        // DriveInfo on Unix resolves the mount containing the supplied path, not an unrelated volume.
        if (OperatingSystem.IsLinux())
        {
            drive = new DriveInfo(_stagingDirectory);
        }

        if (drive.AvailableFreeSpace < _options.MinimumFreeBytes + nextBytes)
        {
            throw new InvalidOperationException("Insufficient image staging space remains above the mandatory free-space reserve.");
        }
    }

    private void EnsureRoots()
    {
        EnsureRoot(_imageDirectory);
        EnsureRoot(_stagingDirectory, true);
    }

    private static void EnsureRoot(string path, bool staging = false)
    {
        string canonical = Path.GetFullPath(path);
        string[] components = canonical.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (components.Length < 2 || components.Any(component => component.Equals("wwwroot", StringComparison.OrdinalIgnoreCase))
            || new[] { "/proc/", "/sys/", "/dev/", "/etc/", "/usr/", "/bin/", "/sbin/", "/run/" }.Any(root => canonical.StartsWith(root, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Image storage cannot use a system or web-served root.");
        }

        DirectoryInfo directory = new(canonical);
        for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
        {
            if (current.Exists)
            {
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0 || current.LinkTarget is not null)
                {
                    throw new InvalidOperationException("Image storage must not contain linked ancestor directories.");
                }

                ImageFileDurability.EnsureTrustedDirectory(current.FullName, staging && current.FullName == directory.FullName);
            }
        }

        if (!directory.Exists)
        {
            if (OperatingSystem.IsLinux())
            {
                UnixFileMode directoryMode = staging
                    ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
                Directory.CreateDirectory(canonical, directoryMode);
            }
            else
            {
                Directory.CreateDirectory(canonical);
            }
        }

        directory.Refresh();
        ImageFileDurability.EnsureTrustedDirectory(canonical, staging);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 || directory.LinkTarget is not null)
        {
            throw new InvalidOperationException("Image storage became a linked directory.");
        }

        if (OperatingSystem.IsLinux())
        {
            UnixFileMode mode = File.GetUnixFileMode(canonical);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0
                || (staging && (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)) != 0))
            {
                throw new InvalidOperationException("Image directories must not be group/world writable; staging must be private.");
            }
        }
    }

    private static void EnsureSameDevice(string source, string destinationDirectory)
    {
        ImageFileDurability.EnsureSameDevice(source, destinationDirectory);
    }

    private void FlushDirectory(string directory)
    {
        _flushDirectory(directory);
    }
}

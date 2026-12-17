extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using ClusterApp::Cluster.Images;
using Microsoft.Extensions.Options;
using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using InspectImagePathReply = ClusterApp::Kvm.Protos.InspectImagePathReply;

public static class ImageTransferClusterRegressionTests
{
    private const string _agentId = "44444444-4444-4444-8444-444444444444";
    private static readonly string _sha256 = new('a', 64);

    public static async Task RunImageTransferClusterRegressionTestsAsync()
    {
        await VerifyReceiptComparisonAsync();
        await VerifyRecoveryFlushFailuresAsync();
        await VerifyInspectPathAsync();
        await DatabaseFixture.RunAsync("image Cluster fencing and publication durability", VerifyDatabaseAsync);
    }

    private static async Task VerifyReceiptComparisonAsync()
    {
        DateTimeOffset timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(7);
        ImageTransferReceipt expected = new(
            Guid.NewGuid().ToString("N"),
            Guid.NewGuid().ToString("N"),
            _agentId,
            "fixture-fingerprint",
            ImageTransferState.Failed,
            "fixture.qcow2",
            512,
            1024,
            _sha256,
            0,
            "fixture-file-identity",
            false,
            false,
            0,
            timestamp,
            timestamp,
            1,
            Guid.NewGuid().ToString("N"),
            "qcow2-strict-v1");
        AssertReceiptEqual(expected, expected, "An unchanged receipt must compare equal.");
        AssertReceiptEqual(expected, expected with { UpdatedAt = timestamp.AddTicks(-7) }, "SQL truncation may discard fractional microseconds from UpdatedAt.");
        AssertReceiptEqual(expected, expected with { UpdatedAt = timestamp.AddTicks(3) }, "SQL rounding may advance UpdatedAt to a microsecond boundary.");
        AssertReceiptEqual(expected, expected with { UpdatedAt = timestamp.AddTicks(-10) }, "The one-microsecond lower precision boundary must remain accepted.");
        AssertReceiptEqual(expected, expected with { UpdatedAt = timestamp.AddTicks(10) }, "The one-microsecond upper precision boundary must remain accepted.");
        AssertReceiptEqual(expected, expected with { UpdatedAt = timestamp.ToOffset(TimeSpan.FromHours(8)) }, "Timestamp precision must compare UTC instants rather than displayed offsets.");

        foreach (ImageTransferReceipt changed in new ImageTransferReceipt[]
        {
            expected with { UpdatedAt = timestamp.AddTicks(-11) },
            expected with { UpdatedAt = timestamp.AddTicks(11) },
            expected with { UploadId = Guid.NewGuid().ToString("N") },
            expected with { VersionId = Guid.NewGuid().ToString("N") },
            expected with { AgentId = Guid.NewGuid().ToString("D") },
            expected with { Fingerprint = "changed-fingerprint" },
            expected with { State = ImageTransferState.Ready },
            expected with { FileName = "changed.qcow2" },
            expected with { PhysicalSizeBytes = 513 },
            expected with { VirtualSizeBytes = 1025 },
            expected with { Sha256 = new string('b', 64) },
            expected with { BytesWritten = 1 },
            expected with { FileIdentity = "changed-file-identity" },
            expected with { PublicationIntent = true },
            expected with { ExistingFile = true },
            expected with { ReservedBytes = 1 },
            expected with { CreatedAt = timestamp.AddTicks(1) },
            expected with { Revision = 2 },
            expected with { AttemptId = Guid.NewGuid().ToString("N") },
            expected with { ValidationVersion = "changed-validator" },
        })
        {
            await ExpectAsync<InvalidOperationException>(() =>
            {
                AssertReceiptEqual(expected, changed, "A receipt mutation outside UpdatedAt storage precision must fail.");
                return Task.CompletedTask;
            });
        }

        await ExpectAsync<InvalidOperationException>(() =>
        {
            AssertReceiptEqual(expected, null, "A missing durable receipt must fail.");
            return Task.CompletedTask;
        });
        Console.WriteLine("PASS images Cluster pure: only UpdatedAt permits one-microsecond UTC precision loss; every other receipt field remains exact");
    }

    private static async Task VerifyRecoveryFlushFailuresAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "kvm-image-durability-seam", "images");
        foreach (int failure in new[] { 1, 2 })
        {
            List<string> flushed = [];
            using ImageTransferService service = CreateService(null!, new ImageTransferOptions { ImageDirectory = directory }, path =>
            {
                flushed.Add(path);
                if (flushed.Count == failure)
                {
                    throw new IOException("Fixture directory fsync failure.");
                }
            });
            ImageTransferReceipt receipt = RecoveryReceipt(service, Metadata());
            await ExpectAsync<IOException>(() => CompleteRecoveryAsync(service, receipt));
            Assert(flushed.Count == failure, "Recovery must propagate either directory fsync failure before attempting a Ready receipt write.");
            Assert(flushed[0] == Path.Combine(Path.GetDirectoryName(directory)!, ".images-staging"), "Recovery must first flush the staging directory affected by rename.");
            if (failure == 2)
            {
                Assert(flushed[1] == directory, "Recovery must flush the destination directory before reporting Ready.");
            }
        }

        Console.WriteLine("PASS images Cluster pure: either recovered-publication directory fsync failure prevents the Ready write");
    }

    private static async Task VerifyInspectPathAsync()
    {
        // Linux rejects every group/world-writable ancestor, including the usual shared /tmp.
        string parent = OperatingSystem.IsLinux() ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.GetTempPath();
        string root = Path.GetFullPath(Path.Combine(parent, $"kvm-image-inspect-{Guid.NewGuid():N}"));
        string directory = Path.Combine(root, "images");
        const string fileName = "fixture-v3.qcow2";
        const string otherAgent = "55555555-5555-4555-8555-555555555555";
        ImageTransferOptions options = new()
        {
            ImageDirectory = directory + Path.DirectorySeparatorChar,
            MaximumPhysicalBytes = 2048,
            MaximumVirtualBytes = 32768,
            ValidationTimeoutSeconds = 10,
        };
        Directory.CreateDirectory(root);
        try
        {
            using ImageTransferService service = CreateService(null!, options, _ => throw new InvalidOperationException("Inspection cannot publish images."));
            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(null, _agentId));
            InitializeReceiptSeam(service, Path.Combine(root, "lease"));
            InspectImagePathReply discovery = await service.InspectPathAsync(null, _agentId);
            Assert(
                discovery.Equals(new InspectImagePathReply { AgentId = _agentId, Directory = directory }),
                "Omitting the path must return only the agent identity and the normalized image directory.");
            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(null, otherAgent));
            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(string.Empty, otherAgent));
            foreach (string invalid in new[]
            {
                string.Empty,
                ".hidden.qcow2",
                "-option.qcow2",
                "fixture.raw",
                "bad..name.qcow2",
                new string('a', 58) + ".qcow2",
                Path.Combine("..", fileName),
                Path.Combine("nested", fileName),
                Path.Combine(directory, "nested", fileName),
                Path.Combine(directory, "..", "images", fileName),
                Path.Combine(root, "images-other", fileName),
            })
            {
                await ExpectAsync<ArgumentException>(() => service.InspectPathAsync(invalid, _agentId));
            }

            await ExpectAsync<OperationCanceledException>(() => service.InspectPathAsync(fileName, _agentId, new CancellationToken(true)));
            Assert(!Directory.Exists(directory) && !Directory.Exists(Path.Combine(root, ".images-staging")), "Discovery and rejected requests must leave storage untouched.");
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            {
                Console.WriteLine("SKIP image inspection file cases because this platform lacks a supported file identity provider.");
                return;
            }

            Directory.CreateDirectory(directory);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync("missing.qcow2", _agentId));
            string path = Path.Combine(directory, fileName);
            byte[] bytes = CreateInspectionImage();
            await File.WriteAllBytesAsync(path, bytes);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            InspectImagePathReply expected = new()
            {
                AgentId = _agentId,
                Directory = directory,
                FileName = fileName,
                SizeBytes = bytes.Length,
                VirtualSizeBytes = 32768,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            };
            Assert(expected.Equals(await service.InspectPathAsync(fileName, _agentId)), "A direct basename must return the exact qcow2 metadata and whole-file SHA-256.");
            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(path, otherAgent));
            await VerifyInspectionBoundsAsync(service, Path.Combine(directory, "invalid.qcow2"));
            await VerifyInspectionLinksAsync(service, path);
            Assert(expected.Equals(await service.InspectPathAsync(path, _agentId)), "The exact absolute path must return the same metadata after rejected inspections.");
            Assert((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes), "Inspection must preserve the image bytes.");
            Console.WriteLine("PASS images Cluster inspection checks directory discovery, agent identity, path restrictions and qcow2 metadata");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static byte[] CreateInspectionImage()
    {
        // Four 512-byte clusters hold the v3 header, empty L1 table, refcount table and refcount block.
        byte[] bytes = new byte[2048];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0x514649fb);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 9);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(24), 32768);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(36), 1);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(40), 512);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(48), 1024);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(96), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(100), 104);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(1024), 1536);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(1536), 0x0001000100010001);
        return bytes;
    }

    private static async Task VerifyInspectionBoundsAsync(ImageTransferService service, string path)
    {
        byte[] bytes = CreateInspectionImage();
        byte[] oversized = [.. bytes, 0];
        await File.WriteAllBytesAsync(path, oversized);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(path, _agentId));
        await File.WriteAllBytesAsync(path, bytes[..103]);
        await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(path, _agentId));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(24), 32769);
        await File.WriteAllBytesAsync(path, bytes);
        await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(path, _agentId));
    }

    private static async Task VerifyInspectionLinksAsync(ImageTransferService service, string path)
    {
        string symbolic = Path.Combine(Path.GetDirectoryName(path)!, "symbolic.qcow2");
        try
        {
            File.CreateSymbolicLink(symbolic, path);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("SKIP image inspection symbolic link because the fixture filesystem or user cannot create one.");
        }

        if (File.Exists(symbolic))
        {
            await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(symbolic, _agentId));
            File.Delete(symbolic);
        }

        string hard = Path.Combine(Path.GetDirectoryName(path)!, "hard.qcow2");
        bool created = OperatingSystem.IsWindows() ? CreateWindowsHardLink(hard, path, IntPtr.Zero) : CreateLinuxHardLink(path, hard) == 0;
        if (!created)
        {
            Console.WriteLine("SKIP image inspection hard link because the fixture filesystem could not create one.");
            return;
        }

        await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(hard, _agentId));
        await ExpectAsync<InvalidOperationException>(() => service.InspectPathAsync(path, _agentId));
        File.Delete(hard);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateWindowsHardLink(string link, string target, IntPtr securityAttributes);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int CreateLinuxHardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string target, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

    private static async Task VerifyDatabaseAsync(DatabaseFixture fixture)
    {
        ImageReceiptStore store = new(fixture.Cluster);
        await store.InitializeAsync();
        string root = Path.Combine(Path.GetTempPath(), $"kvm-image-cluster-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            ImageTransferOptions options = new()
            {
                ImageDirectory = Path.Combine(root, "images"),
                MaximumPhysicalBytes = 1024,
                MaximumStagingBytes = 1024,
                MaximumConcurrentTransfers = 1,
                MaximumVirtualBytes = 1024,
            };
            using ImageTransferService service = CreateService(store, options, _ => { });
            InitializeReceiptSeam(service, Path.Combine(root, "lease"));
            await VerifyAbsentAbortAsync(store, service, options, root);
            await VerifyExistingAbortAsync(store, service, root);
            await VerifyRecoveryPersistenceAsync(store, options);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static async Task VerifyAbsentAbortAsync(ImageReceiptStore store, ImageTransferService service, ImageTransferOptions options, string root)
    {
        ImageUploadMetadata busy = Metadata();
        await ReserveAsync(store, CreateReceipt(service, busy), options);
        ImageUploadMetadata capacityRejected = Metadata();
        await ExpectAsync<InvalidOperationException>(() => ReserveAsync(store, CreateReceipt(service, capacityRejected), options));
        Assert(await store.GetAsync(capacityRejected.UploadId) is null, "Exhausted node capacity can reject a reservation without a durable receipt.");
        ImageTransferReceipt capacityTerminal = await service.AbortAsync(capacityRejected);
        Assert(
            capacityTerminal.State == ImageTransferState.Failed && capacityTerminal.ReservedBytes == 0,
            "Absent abort must remain possible after reservation capacity rejection.");
        AssertReceiptEqual(capacityTerminal, await service.BeginAsync(capacityRejected), "A delayed Begin cannot bypass an absent-attempt terminal fence.");
        ImageUploadMetadata rejected = Metadata() with { PhysicalSizeBytes = 2048, VirtualSizeBytes = 2048 };
        await ExpectAsync<ArgumentException>(() => service.BeginAsync(rejected));
        Assert(await store.GetAsync(rejected.UploadId) is null, "Admission can reject Begin before any durable receipt exists.");

        SemaphoreSlim gate = (SemaphoreSlim)GetField("_gate").GetValue(service)!;
        await gate.WaitAsync();
        Task<ImageTransferReceipt> abort;
        try
        {
            abort = service.AbortAsync(rejected);
            Assert(!abort.IsCompleted, "Absent abort must serialize with Begin and chunk writes on the same service gate.");
        }
        finally
        {
            gate.Release();
        }

        ImageTransferReceipt terminal = await abort;
        Assert(
            terminal.State == ImageTransferState.Failed && terminal.ReservedBytes == 0 && !terminal.PublicationIntent
            && terminal.AttemptId == rejected.AttemptId && terminal.PhysicalSizeBytes == rejected.PhysicalSizeBytes,
            "Absent abort must persist an exact failed tombstone despite exhausted capacity and rejected admission limits.");
        AssertReceiptEqual(terminal, await store.GetAsync(rejected.UploadId), "Zero-reservation cleanup proof must be durable before the abort reply.");
        AssertReceiptEqual(terminal, await service.AbortAsync(rejected), "Repeated exact abort must reuse the immutable tombstone without revision changes.");

        foreach (ImageUploadMetadata changed in new ImageUploadMetadata[]
        {
            rejected with { AttemptId = Guid.NewGuid().ToString("N") },
            rejected with { VersionId = Guid.NewGuid().ToString("N") },
            rejected with { PhysicalSizeBytes = rejected.PhysicalSizeBytes + 1 },
            rejected with { VirtualSizeBytes = rejected.VirtualSizeBytes + 1 },
            rejected with { Sha256 = new string('b', 64) },
        })
        {
            await ExpectAsync<InvalidOperationException>(() => service.AbortAsync(changed));
        }

        await ExpectAsync<InvalidOperationException>(() => service.AbortAsync(rejected, "existing.qcow2"));
        await ExpectAsync<InvalidOperationException>(() => service.AbortAsync(rejected with { ExpectedAgentId = Guid.NewGuid().ToString("D") }));
        AssertReceiptEqual(terminal, await store.GetAsync(rejected.UploadId), "Mismatched attempt metadata must never alter a terminal receipt.");

        ImageTransferOptions expanded = new()
        {
            ImageDirectory = options.ImageDirectory,
            MaximumPhysicalBytes = 4096,
            MaximumStagingBytes = 4096,
            MaximumConcurrentTransfers = 1,
            MaximumVirtualBytes = 4096,
        };
        using ImageTransferService delayed = CreateService(store, expanded, _ => { });
        InitializeReceiptSeam(delayed, Path.Combine(root, "delayed-lease"));
        AssertReceiptEqual(terminal, await delayed.BeginAsync(rejected), "A delayed Begin under relaxed admission limits must observe the failed tombstone without creating staging.");
        await store.InitializeAsync();
        AssertReceiptEqual(terminal, await delayed.BeginAsync(rejected), "A restart must preserve terminal abort fencing rather than permit replay.");
        Assert(!Directory.Exists(options.ImageDirectory) && !Directory.Exists(Path.Combine(root, ".images-staging")), "Fencing and delayed Begin must not touch image directories or files.");
        ImageTransferReceipt occupied = await store.GetAsync(busy.UploadId) ?? throw new InvalidOperationException("Missing capacity receipt.");
        await SaveAsync(store, occupied with { State = ImageTransferState.Failed, ReservedBytes = 0 });
    }

    private static async Task VerifyExistingAbortAsync(ImageReceiptStore store, ImageTransferService service, string root)
    {
        ImageUploadMetadata metadata = Metadata();
        string imageDirectory = Path.Combine(root, "images");
        Directory.CreateDirectory(imageDirectory);
        string existing = Path.Combine(imageDirectory, "discovered.qcow2");
        byte[] bytes = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(existing, bytes);
        ImageTransferReceipt terminal = await service.AbortAsync(metadata, "discovered.qcow2");
        Assert(
            terminal.ExistingFile && terminal.FileName == "discovered.qcow2" && terminal.State == ImageTransferState.Failed && terminal.ReservedBytes == 0,
            "Existing registration abort must bind its discovered basename into the durable terminal fingerprint.");
        AssertReceiptEqual(
            terminal,
            await service.RegisterExistingAsync(metadata, "discovered.qcow2", _agentId),
            "Delayed registration must observe the failed tombstone without invoking validation or modifying the file.");
        await ExpectAsync<InvalidOperationException>(() => service.AbortAsync(metadata, "other.qcow2"));
        await ExpectAsync<InvalidOperationException>(() => service.AbortAsync(metadata));
        Assert((await File.ReadAllBytesAsync(existing)).SequenceEqual(bytes), "Fencing an existing registration must not delete or modify its file.");
        AssertReceiptEqual(terminal, await store.GetAsync(metadata.UploadId), "A mismatched existing basename must leave the original receipt unchanged.");
    }

    private static async Task VerifyRecoveryPersistenceAsync(ImageReceiptStore store, ImageTransferOptions options)
    {
        foreach (int failure in new[] { 1, 2, 0 })
        {
            List<string> flushed = [];
            using ImageTransferService service = CreateService(store, options, path =>
            {
                flushed.Add(path);
                if (failure != 0 && flushed.Count == failure)
                {
                    throw new IOException("Fixture recovered-publication fsync failure.");
                }
            });
            ImageTransferReceipt proposed = RecoveryReceipt(service, Metadata());
            await ReserveAsync(store, proposed, new ImageTransferOptions());
            if (failure != 0)
            {
                await ExpectAsync<IOException>(() => CompleteRecoveryAsync(service, proposed));
                ImageTransferReceipt durable = await store.GetAsync(proposed.UploadId) ?? throw new InvalidOperationException("Missing recovery receipt.");
                AssertReceiptEqual(proposed, durable, "Failed recovery directory fsync must preserve the entire durable receipt.");
                Assert(
                    durable.State == ImageTransferState.Unknown && durable.ReservedBytes == proposed.ReservedBytes && durable.Revision == proposed.Revision,
                    "Failed recovery directory fsync must leave Unknown state and its reservation unchanged.");
                await SaveAsync(store, durable with { State = ImageTransferState.Failed, PublicationIntent = false, ReservedBytes = 0 });
            }
            else
            {
                ImageTransferReceipt ready = await CompleteRecoveryAsync(service, proposed);
                Assert(
                    flushed.Count == 2 && ready.State == ImageTransferState.Ready && ready.ReservedBytes == 0,
                    "Recovered uploaded publication becomes Ready only after both directory flushes succeed.");
                AssertReceiptEqual(ready, await store.GetAsync(proposed.UploadId), "The recovered Ready result must match its durable receipt.");
            }
        }
    }

    private static ImageTransferService CreateService(ImageReceiptStore store, ImageTransferOptions options, Action<string> flush)
    {
        // Receipt/durability seams never execute tools; qualify dummy paths for Windows configuration admission.
        ImageTransferOptions normalized = new()
        {
            ImageDirectory = options.ImageDirectory,
            MaximumPhysicalBytes = options.MaximumPhysicalBytes,
            MaximumVirtualBytes = options.MaximumVirtualBytes,
            MaximumConcurrentTransfers = options.MaximumConcurrentTransfers,
            MaximumStagingBytes = options.MaximumStagingBytes,
            MinimumFreeBytes = options.MinimumFreeBytes,
            IdleTimeoutSeconds = options.IdleTimeoutSeconds,
            OverallTimeoutSeconds = options.OverallTimeoutSeconds,
            ValidationTimeoutSeconds = options.ValidationTimeoutSeconds,
            BubblewrapPath = Path.GetFullPath(options.BubblewrapPath),
            PrlimitPath = Path.GetFullPath(options.PrlimitPath),
            QemuImgPath = Path.GetFullPath(options.QemuImgPath),
            SandboxUid = options.SandboxUid,
            SandboxGid = options.SandboxGid,
            SandboxMemoryBytes = options.SandboxMemoryBytes,
            SandboxProcessLimit = options.SandboxProcessLimit,
            SandboxCpuSeconds = options.SandboxCpuSeconds,
            MaximumToolOutputBytes = options.MaximumToolOutputBytes,
        };
        return (ImageTransferService)(Activator.CreateInstance(
            typeof(ImageTransferService),
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [store, Options.Create(normalized), new Func<string>(() => _agentId), flush],
            null)
            ?? throw new InvalidOperationException("The image durability seam was not found."));
    }

    private static void InitializeReceiptSeam(ImageTransferService service, string leasePath)
    {
        // Exercise receipt fencing without initializing real host storage, sandbox tools or filesystem trust policy.
        GetField("_lease").SetValue(service, new FileStream(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None));
        GetField("_initialized").SetValue(service, true);
    }

    private static FieldInfo GetField(string name)
    {
        return typeof(ImageTransferService).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing image service field {name}.");
    }

    private static ImageUploadMetadata Metadata()
    {
        return new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), _agentId, 512, _sha256, Guid.NewGuid().ToString("N"), 1024);
    }

    private static ImageTransferReceipt CreateReceipt(ImageTransferService service, ImageUploadMetadata metadata)
    {
        MethodInfo method = typeof(ImageTransferService).GetMethod("CreateReceipt", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing image receipt creation seam.");
        return (ImageTransferReceipt)(method.Invoke(service, [metadata, $"img_{metadata.VersionId}.qcow2", false])
            ?? throw new InvalidOperationException("No proposed image receipt was returned."));
    }

    private static ImageTransferReceipt RecoveryReceipt(ImageTransferService service, ImageUploadMetadata metadata)
    {
        return CreateReceipt(service, metadata) with
        {
            State = ImageTransferState.Unknown,
            PublicationIntent = true,
            BytesWritten = metadata.PhysicalSizeBytes,
            FileIdentity = "fixture-validated-file-identity",
            ValidationVersion = "qcow2-strict-v1",
        };
    }

    private static Task<(ImageTransferReceipt Receipt, bool Created)> ReserveAsync(ImageReceiptStore store, ImageTransferReceipt receipt, ImageTransferOptions options)
    {
        MethodInfo method = typeof(ImageReceiptStore).GetMethod("ReserveAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing image receipt reservation seam.");
        return (Task<(ImageTransferReceipt Receipt, bool Created)>)(method.Invoke(store, [receipt, options, CancellationToken.None])
            ?? throw new InvalidOperationException("No reservation task was returned."));
    }

    private static Task<ImageTransferReceipt> SaveAsync(ImageReceiptStore store, ImageTransferReceipt receipt)
    {
        MethodInfo method = typeof(ImageReceiptStore).GetMethod("SaveAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing image receipt persistence seam.");
        return (Task<ImageTransferReceipt>)(method.Invoke(store, [receipt, CancellationToken.None])
            ?? throw new InvalidOperationException("No receipt persistence task was returned."));
    }

    private static Task<ImageTransferReceipt> CompleteRecoveryAsync(ImageTransferService service, ImageTransferReceipt receipt)
    {
        MethodInfo method = typeof(ImageTransferService).GetMethod("CompleteRecoveredPublicationAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing recovered publication durability seam.");
        return (Task<ImageTransferReceipt>)(method.Invoke(service, [receipt, CancellationToken.None])
            ?? throw new InvalidOperationException("No recovered publication task was returned."));
    }

    private static void AssertReceiptEqual(ImageTransferReceipt expected, ImageTransferReceipt? actual, string message)
    {
        if (actual is null)
        {
            throw new InvalidOperationException(message + " The durable receipt is missing.");
        }

        // SQL timestamps have microsecond precision; JSON preserves CreatedAt and all other receipt fields exactly.
        Assert(actual with { UpdatedAt = expected.UpdatedAt } == expected, message + " A field other than UpdatedAt changed.");
        long updatedAtDifference = actual.UpdatedAt.UtcTicks - expected.UpdatedAt.UtcTicks;
        Assert(updatedAtDifference is >= -10 and <= 10, message + $" UpdatedAt differs by {updatedAtDifference} UTC ticks; at most 10 are allowed.");
    }

    private static async Task ExpectAsync<TException>(Func<Task> action)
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

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

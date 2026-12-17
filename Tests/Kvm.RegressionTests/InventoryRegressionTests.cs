extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Persistence;
using ClusterApp::Cluster.Services;
using ClusterApp::Kvm.Protos;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;

public static class InventoryRegressionTests
{
    public static async Task RunInventoryRegressionTestsAsync()
    {
        await RunWithoutDatabaseAsync();
        await DatabaseFixture.RunAsync("inventory and execution journal", RunDatabaseAsync);
    }

    private static async Task RunWithoutDatabaseAsync()
    {
        ClusterDatabaseClient unavailable = new("Server=127.0.0.1;Port=1;User ID=kvm_regression;Database=kvm_regression_unavailable;Connection Timeout=1;Pooling=false;SslMode=None");
        ClusterDatabase database = new(unavailable);
        ClusterExecutionInterceptor interceptor = new(database, NullLogger<ClusterExecutionInterceptor>.Instance);
        bool mutated = false;
        try
        {
            await interceptor.UnaryServerHandler<CreateVirtualMachineRequest, VirtualMachineReply>(
                new CreateVirtualMachineRequest { Name = "must-not-run" },
                new JournalContext("CreateVirtualMachine"),
                (_, _) =>
                {
                    mutated = true;
                    return Task.FromResult(new VirtualMachineReply());
                });
            throw new InvalidOperationException("A mutation must fail when the journal cannot record its start.");
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Unavailable)
        {
            Assert(!mutated, "Journal start failure must prevent the host continuation.");
            Assert(!exception.Status.Detail.Contains("127.0.0.1", StringComparison.Ordinal), "Journal failure must not disclose connection details.");
        }

        NodeInventoryReply expected = new() { HostName = "read-only" };
        NodeInventoryReply actual = await interceptor.UnaryServerHandler<NodeInventoryRequest, NodeInventoryReply>(
            new NodeInventoryRequest(),
            new JournalContext("GetNodeInventory"),
            (_, _) => Task.FromResult(expected));
        Assert(ReferenceEquals(actual, expected), "Reads must bypass the mutation journal, including when its database is unavailable.");

        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        NodeInventoryService inventory = new(Options.Create(new ProvisioningOptions()), database);
        try
        {
            await inventory.GetAsync(cancelled.Token);
            throw new InvalidOperationException("An already-cancelled inventory request must stop before collection or persistence.");
        }
        catch (OperationCanceledException)
        {
        }

        Console.WriteLine("PASS inventory: unavailable journal prevents mutations, reads bypass journaling, cancellation propagates");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ClusterDatabaseClient sql = fixture.Cluster;
        ClusterDatabase database = new(sql);
        await database.InitializeAsync();
        await database.InitializeAsync();
        await VerifyInventoryAsync(database, sql);
        await VerifyUnsignedSizesAsync(database, sql);
        await VerifyJournalAsync(database, sql);
    }

    private static async Task VerifyUnsignedSizesAsync(ClusterDatabase database, ClusterDatabaseClient sql)
    {
        ulong[] sizes = [0, (ulong)long.MaxValue, (ulong)long.MaxValue + 1, ulong.MaxValue];
        NodeInventoryReply snapshot = new() { HostName = "unsigned-boundaries", ObservedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) };
        for (int index = 0; index < sizes.Length; index++)
        {
            snapshot.Images.Add(new NodeImage
            {
                File = $"boundary-{index}.qcow2",
                FileSizeBytes = sizes[index],
                VirtualSizeBytes = sizes[index],
                LastModifiedAt = snapshot.ObservedAt,
                Qcow2HeaderValid = true,
            });
        }

        snapshot.Images.Add(new NodeImage { File = "absent.qcow2", LastModifiedAt = snapshot.ObservedAt });
        await database.SaveInventoryAsync(snapshot);
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        await using (DbCommand command = TestSql.Command(connection, null, "SELECT file,size,virtual_size FROM kvm_cluster_images ORDER BY file"))
        await using (DbDataReader reader = await command.ExecuteReaderAsync())
        {
            Assert(await reader.ReadAsync() && reader.GetString(0) == "absent.qcow2" && reader.IsDBNull(2), "An absent optional unsigned size must remain SQL NULL.");
            foreach (ulong expected in sizes)
            {
                Assert(await reader.ReadAsync() && Convert.ToUInt64(reader.GetValue(1), CultureInfo.InvariantCulture) == expected && Convert.ToUInt64(reader.GetValue(2), CultureInfo.InvariantCulture) == expected, "Both size columns must preserve zero, Int64.MaxValue, Int64.MaxValue+1 and UInt64.MaxValue without rounding.");
            }

            Assert(!await reader.ReadAsync(), "Every boundary image must persist exactly once.");
        }

        await using DbCommand stored = TestSql.Command(connection, null, "SELECT snapshot_json FROM kvm_cluster_inventory WHERE id=1");
        Assert(NodeInventoryReply.Parser.ParseJson((string)(await stored.ExecuteScalarAsync())!).Equals(snapshot), "Unsigned boundary values and optional absence must also round-trip through snapshot JSON.");
        Console.WriteLine($"PASS inventory MySQL: all unsigned 64-bit boundaries and nullable values round-trip exactly");
    }

    private static async Task VerifyInventoryAsync(ClusterDatabase database, ClusterDatabaseClient sql)
    {
        string root = Path.Combine(Path.GetTempPath(), $"kvm-inventory-reg-{Guid.NewGuid():N}");
        string images = Path.Combine(root, "images");
        string storage = Path.Combine(root, "storage");
        string tools = Path.Combine(root, "tools");
        string code = Path.Combine(root, "firmware-code.fd");
        string variables = Path.Combine(root, "firmware-vars.fd");
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        Directory.CreateDirectory(images);
        Directory.CreateDirectory(storage);
        Directory.CreateDirectory(tools);
        try
        {
            const ulong virtualSize = 9_223_372_036_854_775_809;
            await WriteImageAsync(Path.Combine(images, "approved-v2.qcow2"), 2, 4UL * 1024 * 1024 * 1024);
            await WriteImageAsync(Path.Combine(images, "approved-v3.QCOW2"), 3, virtualSize);
            await WriteImageAsync(Path.Combine(images, "bad-version.qcow2"), 1, 1);
            await File.WriteAllBytesAsync(Path.Combine(images, "bad-magic.qcow2"), new byte[72]);
            await File.WriteAllBytesAsync(Path.Combine(images, "truncated.qcow2"), [0x51, 0x46, 0x49, 0xfb]);
            await WriteImageAsync(Path.Combine(images, "not approved.qcow2"), 2, 1);
            await WriteImageAsync(Path.Combine(images, new string('a', 58) + ".qcow2"), 2, 1);
            string nested = Directory.CreateDirectory(Path.Combine(images, "nested")).FullName;
            await WriteImageAsync(Path.Combine(nested, "hidden.qcow2"), 2, 1);
            await File.WriteAllBytesAsync(code, [1]);
            await File.WriteAllBytesAsync(variables, [1]);
            await File.WriteAllBytesAsync(Path.Combine(tools, OperatingSystem.IsWindows() ? "virsh.exe" : "virsh"), [1]);
            Environment.SetEnvironmentVariable("PATH", tools);
            ProvisioningOptions configuration = new()
            {
                BaseImageDirectory = images + Path.DirectorySeparatorChar,
                VirtualMachineDirectory = storage,
                OvmfCodePath = code,
                OvmfVarsTemplatePath = variables,
                AllowedBridges = ["approved0", "approved0", "_.-", "bad/name", "bad\n", new string('a', 16)],
                MaximumMemoryMiB = 1,
                MaximumVirtualCpuCount = 1000,
                MaximumVirtualMachines = 0,
            };
            NodeInventoryService service = new(Options.Create(configuration), database);
            NodeInventoryReply inventory = await service.GetAsync(CancellationToken.None);
            Assert(inventory.ImageDirectoryAvailable && inventory.StorageDirectoryAvailable && inventory.FirmwareAvailable, "Existing approved roots and both firmware files must be available.");
            Assert(inventory.Images.Count == 5 && !inventory.ImagesTruncated, "Only safe direct qcow2 file names of at most 63 characters may be listed.");
            NodeImage version2 = inventory.Images.Single(image => image.File == "approved-v2.qcow2");
            NodeImage version3 = inventory.Images.Single(image => image.File == "approved-v3.QCOW2");
            Assert(version2.Qcow2HeaderValid && version2.VirtualSizeBytes == 4UL * 1024 * 1024 * 1024, "Version 2 qcow2 size must be read as big-endian bytes.");
            Assert(version3.Qcow2HeaderValid && version3.VirtualSizeBytes == virtualSize, "Version 3 qcow2 size must preserve the full unsigned 64-bit range.");
            Assert(inventory.Images.Where(image => image.File.StartsWith("bad-", StringComparison.Ordinal) || image.File == "truncated.qcow2").All(image => !image.Qcow2HeaderValid && !image.HasVirtualSizeBytes), "Invalid or short headers must not fabricate a virtual size.");
            Assert(inventory.AllowedBridges.SequenceEqual(new[] { "_.-", "approved0" }), "Only valid distinct configured bridge approvals may be advertised.");
            Assert(inventory.Tools.Count == 6 && inventory.Tools.Single(tool => tool.Name == "virsh").Available && inventory.Tools.Where(tool => tool.Name != "virsh").All(tool => !tool.Available), "Tool availability must observe PATH file presence without executing files.");
            Assert(inventory.MaximumMemoryMib == 512 && inventory.MaximumVirtualCpuCount == 256 && inventory.MaximumVirtualMachines == 1, "Advertised limits must match the provisioning clamps.");
            string snapshot = JsonFormatter.Default.Format(inventory);
            Assert(!snapshot.Contains(root, StringComparison.Ordinal) && !snapshot.Contains(root.Replace('\\', '/'), StringComparison.Ordinal), "Inventory must not expose absolute host configuration paths.");

            await using (DbConnection connection = await TestSql.OpenAsync(sql))
            {
                await using DbCommand count = TestSql.Command(connection, null, "SELECT COUNT(*) FROM kvm_cluster_images");
                Assert(Convert.ToInt32(await count.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 5, "Observed images must be persisted.");
                await using DbCommand image = TestSql.Command(connection, null, "SELECT virtual_size FROM kvm_cluster_images WHERE file=@file", ("file", "approved-v3.QCOW2"));
                Assert(Convert.ToUInt64(await image.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == virtualSize, "The database must preserve unsigned virtual sizes.");
                await using DbCommand stored = TestSql.Command(connection, null, "SELECT snapshot_json FROM kvm_cluster_inventory WHERE id=1");
                Assert(NodeInventoryReply.Parser.ParseJson((string)(await stored.ExecuteScalarAsync())!).Equals(inventory), "Persisted inventory JSON must round-trip without losing optional fields.");
            }

            File.Delete(Path.Combine(images, "approved-v2.qcow2"));
            await service.GetAsync(CancellationToken.None);
            await using (DbConnection connection = await TestSql.OpenAsync(sql))
            {
                await using DbCommand stale = TestSql.Command(connection, null, "SELECT COUNT(*) FROM kvm_cluster_images WHERE file='approved-v2.qcow2'");
                Assert(Convert.ToInt32(await stale.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0, "A replaced inventory must remove stale image rows.");
            }

            await VerifyLinksAsync(root, images, storage, database, sql);
            ProvisioningOptions missingConfiguration = new()
            {
                BaseImageDirectory = Path.Combine(root, "missing-images"),
                VirtualMachineDirectory = Path.Combine(root, "missing-storage"),
                OvmfCodePath = code,
                OvmfVarsTemplatePath = Path.Combine(root, "missing-firmware"),
            };
            NodeInventoryService missingService = new(Options.Create(missingConfiguration), database);
            NodeInventoryReply missing = await missingService.GetAsync(CancellationToken.None);
            Assert(!missing.ImageDirectoryAvailable && !missing.StorageDirectoryAvailable && !missing.FirmwareAvailable && !missing.HasStorageTotalBytes && !missing.HasStorageAvailableBytes, "Missing directories and firmware must report unavailable with absent capacity.");

            string capped = Directory.CreateDirectory(Path.Combine(root, "capped")).FullName;
            for (int index = 0; index < 1001; index++)
            {
                await WriteImageAsync(Path.Combine(capped, $"image-{index:D4}.qcow2"), 2, 1);
            }

            NodeInventoryService cappedService = new(
                Options.Create(new ProvisioningOptions { BaseImageDirectory = capped, VirtualMachineDirectory = storage }),
                database);
            NodeInventoryReply truncated = await cappedService.GetAsync(CancellationToken.None);
            Assert(truncated.Images.Count == 1000 && truncated.ImagesTruncated, "Image enumeration must expose its 1000-entry cap explicitly.");
            Console.WriteLine($"PASS inventory MySQL: qcow2 versions/invalid headers, safe names, bridges/tools/limits, snapshot round-trip, stale rows and truncation");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Directory.Delete(root, true);
        }
    }

    private static async Task VerifyLinksAsync(string root, string images, string storage, ClusterDatabase database, ClusterDatabaseClient sql)
    {
        string fileLink = Path.Combine(images, "linked.qcow2");
        string directoryLink = Path.Combine(root, "linked-root");
        try
        {
            File.CreateSymbolicLink(fileLink, Path.Combine(images, "approved-v3.QCOW2"));
            Directory.CreateSymbolicLink(directoryLink, root);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("SKIP inventory symbolic-link integration: the OS denied creating a disposable test link.");
            return;
        }

        try
        {
            NodeInventoryReply direct = await new NodeInventoryService(Options.Create(new ProvisioningOptions { BaseImageDirectory = images, VirtualMachineDirectory = storage }), database).GetAsync(CancellationToken.None);
            Assert(direct.Images.All(image => image.File != "linked.qcow2"), "A linked qcow2 file must never be advertised.");
            NodeInventoryReply ancestor = await new NodeInventoryService(Options.Create(new ProvisioningOptions { BaseImageDirectory = Path.Combine(directoryLink, "images"), VirtualMachineDirectory = storage }), database).GetAsync(CancellationToken.None);
            Assert(!ancestor.ImageDirectoryAvailable && ancestor.Images.Count == 0, "Any linked ancestor of an image root must be rejected.");
            Console.WriteLine($"PASS inventory MySQL: file links and linked root ancestors are rejected");
        }
        finally
        {
            File.Delete(fileLink);
            Directory.Delete(directoryLink);
        }
    }

    private static async Task VerifyJournalAsync(ClusterDatabase database, ClusterDatabaseClient sql)
    {
        JournalLogger logger = new();
        ClusterExecutionInterceptor interceptor = new(database, logger);
        JournalContext context = new("CreateVirtualMachine", "invalid/request-id");
        VirtualMachineReply expected = new();
        VirtualMachineReply result = await interceptor.UnaryServerHandler<CreateVirtualMachineRequest, VirtualMachineReply>(
            new CreateVirtualMachineRequest { Name = "audit-vm", CloudInit = new CloudInitConfig { UserName = "private-cloud-init-marker" } },
            context,
            (_, _) => Task.FromResult(expected));
        Assert(ReferenceEquals(result, expected), "Successful journaling must preserve the host response.");
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await using DbCommand command = TestSql.Command(connection, null, "SELECT method,resource,correlation,status,completed_at FROM kvm_cluster_executions ORDER BY id DESC LIMIT 1");
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            Assert(await reader.ReadAsync(), "A mutation must create a journal row.");
            Assert(reader.GetString(0).EndsWith("/CreateVirtualMachine", StringComparison.Ordinal) && reader.GetString(1) == "audit-vm", "The journal must retain only method and safe resource identity.");
            Assert(Guid.TryParseExact(reader.GetString(2), "N", out _) && reader.GetString(3) == "OK" && !reader.IsDBNull(4), "Invalid correlation IDs must be replaced and success recorded with a terminal time.");
        }

        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await using DbCommand columns = TestSql.Command(
                connection,
                null,
                "SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY ORDINAL_POSITION) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='kvm_cluster_executions'");
            Assert((string)(await columns.ExecuteScalarAsync())! == "id,method,resource,correlation,started_at,completed_at,status", "The journal schema must not persist request/reply payloads or secrets.");
        }

        bool renamed = false;
        OpenVncConsoleReply console = new() { SessionId = "session", Password = "must-not-be-journaled" };
        try
        {
            OpenVncConsoleReply reply = await interceptor.UnaryServerHandler<OpenVncConsoleRequest, OpenVncConsoleReply>(
                new OpenVncConsoleRequest { Name = "audit-vm" },
                new JournalContext("OpenVncConsole", "terminal-write-failure"),
                async (_, _) =>
                {
                    await DatabaseFixture.RenameTableAsync(sql, "kvm_cluster_executions", "kvm_cluster_executions_suspended");
                    renamed = true;
                    return console;
                });
            Assert(ReferenceEquals(reply, console) && logger.CriticalCount == 1, "Terminal journal failure must preserve a successful host result and log critical.");
        }
        finally
        {
            if (renamed)
            {
                await DatabaseFixture.RenameTableAsync(sql, "kvm_cluster_executions_suspended", "kvm_cluster_executions");
            }
        }

        await database.InitializeAsync();
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await using DbCommand unknown = TestSql.Command(connection, null, "SELECT status FROM kvm_cluster_executions WHERE correlation='terminal-write-failure'");
            Assert((string)(await unknown.ExecuteScalarAsync())! == "Unknown", "Restart must mark interrupted journal entries Unknown without replaying host work.");
        }

        Console.WriteLine($"PASS journal MySQL: sanitized starts/statuses, terminal-write failure preserves success, restart marks Unknown");
    }

    private static async Task WriteImageAsync(string path, uint version, ulong virtualSize)
    {
        byte[] header = new byte[version == 3 ? 104 : 72];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 0x514649fb);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), version);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(24, 8), virtualSize);
        await File.WriteAllBytesAsync(path, header);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class JournalLogger : ILogger<ClusterExecutionInterceptor>
    {
        public int CriticalCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Critical)
            {
                CriticalCount++;
            }
        }
    }

    private sealed class JournalContext(string method, string? correlation = null) : ServerCallContext
    {
        private readonly Metadata _requestHeaders = CreateHeaders(correlation);
        private readonly Metadata _responseTrailers = new();
        private readonly AuthContext _authContext = new(null, new Dictionary<string, List<AuthProperty>>());
        private Status _status = Status.DefaultSuccess;
        private WriteOptions? _writeOptions;

        protected override string MethodCore => $"/kvm.cluster.v1.ClusterAgent/{method}";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "ipv4:127.0.0.1:1";

        protected override DateTime DeadlineCore => DateTime.MaxValue;

        protected override Metadata RequestHeadersCore => _requestHeaders;

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore => _responseTrailers;

        protected override Status StatusCore
        {
            get => _status;
            set => _status = value;
        }

        protected override WriteOptions? WriteOptionsCore
        {
            get => _writeOptions;
            set => _writeOptions = value;
        }

        protected override AuthContext AuthContextCore => _authContext;

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        {
            throw new NotSupportedException();
        }

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
        {
            return Task.CompletedTask;
        }

        private static Metadata CreateHeaders(string? correlation)
        {
            Metadata headers = new();
            if (correlation is not null)
            {
                headers.Add("x-kvmcontrol-request-id", correlation);
            }

            return headers;
        }
    }
}

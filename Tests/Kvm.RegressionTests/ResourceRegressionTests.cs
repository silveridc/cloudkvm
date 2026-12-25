using Control.Data.Context;
using Control.Model.Options;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;

public static class ResourceRegressionTests
{
    private static readonly AdminActor _actor = new("resource-regression", "regression-admin", "Resource regression", "administrator", true, []);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static async Task RunResourceRegressionTestsAsync()
    {
        VerifyPermissions();
        VerifyInventoryMapping();
        await VerifyClientPolicyAsync();
        await VerifyInputRejectionAsync();
        await DatabaseFixture.RunAsync("resource directory", RunDatabaseAsync, control: true);
    }

    private static void VerifyPermissions()
    {
        AdminActor reader = new("reader", "reader", "Scoped reader", "reader", false, ["Node-A", "node-b"]);
        Assert(reader.Can("nodes.read", "NODE-a") && reader.Can("inventory.read", "NODE-B"), "Node grants must compare stable names without case sensitivity.");
        Assert(reader.Can("nodes.read") && !reader.Can("nodes.read", "node-c"), "Collection permission must not grant an unassigned node.");
        Assert(!reader.Can("vm.write", "node-a") && !reader.Can("vm.console", "node-a") && !reader.Can("resources.write") && !reader.Can("access.manage") && !reader.Can("audit.read"), "Readers must not acquire mutation, console, resource, account, or audit permissions.");
        Assert(!reader.Can("nodes.read", string.Empty) && !reader.Can("nodes.read", " \t") && !reader.Can("nodes.read", " node-a"), "Blank or decorated node identities must not match a scoped grant.");
        AdminActor emptyScope = reader with { Nodes = [] };
        Assert(!emptyScope.Can("nodes.read", "node-a"), "An empty node scope must deny every concrete node.");
        AdminActor allReader = reader with { AllNodes = true };
        Assert(allReader.Can("inventory.read", "other-node") && !allReader.Can("vm.write", "other-node"), "All-nodes access must not increase the role's permissions.");
        AdminActor operatorActor = reader with { Role = "operator" };
        Assert(operatorActor.Can("vm.write", "NODE-A") && operatorActor.Can("vm.console", "node-b") && operatorActor.Can("network.write", "node-a"), "Operators may manage workloads only within their node scope.");
        Assert(!operatorActor.Can("vm.write", "other-node") && !operatorActor.Can("resources.write") && !operatorActor.Can("access.manage") && !operatorActor.Can("audit.read"), "Operators must not cross node scopes or manage the directory and access policy.");
        AdminActor administrator = reader with { Role = "administrator", AllNodes = true, Nodes = [] };
        Assert(administrator.Can("resources.write") && administrator.Can("access.manage") && administrator.Can("audit.read") && administrator.Can("nodes.read", "any-node"), "Administrators must retain the declared global and node permissions.");
        foreach (AdminActor actor in new[] { reader, operatorActor, administrator, allReader })
        {
            Assert(!actor.Can("future.permission", "node-a") && !actor.Can("*") && !actor.Can("Nodes.Read", "node-a") && !actor.Can(string.Empty), "Unknown, wildcard, empty, or differently cased permissions must fail closed for every role.");
            Assert(!actor.Can("nodes.read", "\n"), "Even global node access must reject a blank node identity.");
        }

        AdminActor unknownRole = administrator with { Role = "future-administrator", AllNodes = true };
        Assert(!unknownRole.Can("nodes.read", "node-a") && !unknownRole.Can("resources.write") && AdminPermissions.ForRole(null).Count == 0, "Unknown or absent roles must fail closed.");
        IReadOnlyList<AdminRoleDescriptor> roles = AdminPermissions.DescribeRoles();
        Assert(roles.Count == 3 && roles.All(role => role.Permissions.Distinct(StringComparer.Ordinal).Count() == role.Permissions.Count), "Published roles must be distinct and contain no duplicate permissions.");
        Console.WriteLine("PASS resources: actor role boundaries, case-insensitive node scopes, unknown permissions and roles");
    }

    private static void VerifyInventoryMapping()
    {
        NodeInventoryReply missing = new()
        {
            HostName = "inventory-host",
            AgentVersion = "test-agent",
            ObservedAt = "2026-11-17T12:00:00Z",
            MaximumMemoryMib = 262144,
            MaximumVirtualCpuCount = 64,
            MaximumVirtualMachines = 512,
            ImagesTruncated = true,
        };
        missing.Images.Add(new NodeImage { File = "unknown.qcow2", FileSizeBytes = 123, LastModifiedAt = "2026-11-17T11:00:00Z" });
        missing.AllowedBridges.Add("br-approved");
        missing.Tools.Add(new NodeTool { Name = "virsh", Available = true });
        NodeInventoryResource absent = NodeInventoryResource.FromReply(missing);
        Assert(absent.StorageTotalBytes is null && absent.StorageAvailableBytes is null && absent.Images.Single().VirtualSizeBytes is null, "Absent protobuf capacity fields must remain null, rather than becoming zero.");
        Assert(absent.HostName == missing.HostName && absent.AgentVersion == missing.AgentVersion && absent.ObservedAt == missing.ObservedAt && absent.MaximumMemoryMiB == 262144 && absent.MaximumVirtualCpuCount == 64 && absent.MaximumVirtualMachines == 512 && absent.ImagesTruncated, "Inventory identity, limits, observation time, and truncation must survive mapping.");
        Assert(absent.AllowedBridges.SequenceEqual(new[] { "br-approved" }) && absent.Tools.Single() == new NodeToolResource("virsh", true) && absent.Images.Single().FileSizeBytes == 123, "Approved bridges, tools, and image metadata must survive mapping.");
        NodeInventoryReply present = missing.Clone();
        present.StorageTotalBytes = ulong.MaxValue;
        present.StorageAvailableBytes = 0;
        present.ImageDirectoryAvailable = true;
        present.StorageDirectoryAvailable = true;
        present.FirmwareAvailable = true;
        present.Images[0].Qcow2HeaderValid = true;
        present.Images[0].VirtualSizeBytes = 0;
        present.Images.Add(new NodeImage { File = "large.qcow2", VirtualSizeBytes = ulong.MaxValue });
        NodeInventoryResource values = NodeInventoryResource.FromReply(present);
        Assert(values.StorageTotalBytes == ulong.MaxValue && values.StorageAvailableBytes == 0 && values.Images[0].VirtualSizeBytes == 0 && values.Images[1].VirtualSizeBytes == ulong.MaxValue, "Present zero values and the full unsigned 64-bit range must not be lost.");
        Assert(values.ImageDirectoryAvailable && values.StorageDirectoryAvailable && values.FirmwareAvailable && values.Images[0].Qcow2HeaderValid, "Inventory availability and header flags must be preserved.");
        missing.Images[0].File = "changed.qcow2";
        missing.Tools[0].Available = false;
        missing.AllowedBridges.Clear();
        Assert(absent.Images.Single().File == "unknown.qcow2" && absent.Tools.Single().Available && absent.AllowedBridges.Count == 1, "DTO snapshots must not retain mutable protobuf collections or entries.");
        Console.WriteLine("PASS resources: inventory absent versus zero capacities, unsigned range, limits and detached DTO snapshots");
    }

    private static async Task VerifyClientPolicyAsync()
    {
        MutableNodeRegistry registry = new();
        using ClusterClientFactory factory = new(registry);
        Assert(!factory.TryCreate("missing", out ClusterAgent.ClusterAgentClient? missing) && missing is null, "Unavailable nodes must not produce clients.");
        NodeConnection approved = new("node-a", "https://127.0.0.1:1", false, "offline-regression-token");
        registry.Connection = approved;
        Assert(factory.TryCreate("NODE-A", out ClusterAgent.ClusterAgentClient? retained) && retained is not null, "Factory lookup must use the registry's case-insensitive node identity.");
        ClusterAgent.ClusterAgentClient client = retained!;
        registry.Connection = null;
        await ExpectRpcAsync(
            async () =>
            {
                using AsyncUnaryCall<NodeInventoryReply> call = client.GetNodeInventoryAsync(new NodeInventoryRequest());
                await call.ResponseAsync;
            },
            StatusCode.Unavailable,
            "A retained client must reject a node removed or disabled after client creation.");
        ExpectRpc(() => client.GetHostStatus(new HostStatusRequest()), StatusCode.Unavailable, "Blocking calls must also re-read current node availability.");
        registry.Connection = approved with { RpcToken = " " };
        Assert(!factory.TryCreate("node-a", out ClusterAgent.ClusterAgentClient? tokenless) && tokenless is null, "Nodes with blank current credentials must be unavailable.");
        await ExpectRpcAsync(
            async () =>
            {
                using AsyncUnaryCall<NodeInventoryReply> call = client.GetNodeInventoryAsync(new NodeInventoryRequest());
                await call.ResponseAsync;
            },
            StatusCode.Unavailable,
            "A retained client must not reuse credentials after they are removed.");
        registry.Connection = approved with { Maintenance = true };
        await ExpectRpcAsync(
            async () =>
            {
                using AsyncUnaryCall<VirtualMachineReply> call = client.CreateVirtualMachineAsync(new CreateVirtualMachineRequest { Name = "must-not-run" });
                await call.ResponseAsync;
            },
            StatusCode.FailedPrecondition,
            "A retained client must block mutations when maintenance is enabled later.");
        ExpectRpc(() => client.CreateBridge(new CreateBridgeRequest()), StatusCode.FailedPrecondition, "Blocking network mutations must obey current maintenance policy.");
        await ExpectRpcAsync(
            async () =>
            {
                using AsyncUnaryCall<OpenVncConsoleReply> call = client.OpenVncConsoleAsync(new OpenVncConsoleRequest { Name = "must-not-run" });
                await call.ResponseAsync;
            },
            StatusCode.FailedPrecondition,
            "Console creation must be rejected before transport creation during maintenance.");
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        // Cancellation occurs before transport startup, so approved reads never contact the loopback authority.
        await ExpectCancelledReadAsync(() => client.GetNodeInventoryAsync(new NodeInventoryRequest(), cancellationToken: cancelled.Token));
        await ExpectCancelledReadAsync(() => client.GetHostStatusAsync(new HostStatusRequest(), cancellationToken: cancelled.Token));
        await ExpectCancelledReadAsync(() => client.GetNodeMetricsAsync(new NodeMetricsRequest(), cancellationToken: cancelled.Token));
        registry.Connection = approved with { RpcToken = "rotated-offline-token", Address = "https://127.0.0.1:2" };
        await ExpectCancelledReadAsync(() => client.GetNodeInventoryAsync(new NodeInventoryRequest(), cancellationToken: cancelled.Token));
        factory.Dispose();
        await ExpectExceptionAsync<ObjectDisposedException>(
            async () =>
            {
                using AsyncUnaryCall<NodeInventoryReply> call = client.GetNodeInventoryAsync(new NodeInventoryRequest(), cancellationToken: cancelled.Token);
                await call.ResponseAsync;
            },
            "Retained clients must stop resolving after the factory is disposed.");
        Console.WriteLine("PASS resources: retained RPC clients enforce current disabled, token, maintenance and disposal policy before transport");
    }

    private static async Task VerifyInputRejectionAsync()
    {
        ControlDatabase unavailable = new("Server=127.0.0.1;Port=1;User ID=kvm_regression;Database=kvm_resource_reg_unavailable;Connection Timeout=1;Pooling=false;SslMode=None");
        ResourceStore store = new(unavailable, new EphemeralDataProtectionProvider(), Options.Create(new ClustersOptions()));
        NodeInput valid = new("node-valid", "Valid node", "https://127.0.0.1:1", null, null, true, false, false, "validation-marker");
        foreach (string? name in new string?[] { null, string.Empty, "-node", ".node", "_node", "../node", "node/name", "node\\name", "node name", " node", "node\n", "node\r\n", "node\0", new('n', 64) })
        {
            await ExpectResourceAsync(() => store.SaveNodeAsync(null, valid with { Name = name }, _actor, "invalid-node-name", CancellationToken.None), 400, "Unsafe node names, including a final newline, must be rejected before opening the database.");
        }

        foreach (string address in new[] { string.Empty, "relative", "http://127.0.0.1:1", "https://user:password@127.0.0.1:1", "https://127.0.0.1:1/rpc", "https://127.0.0.1:1/?key=value", "https://127.0.0.1:1/#fragment", "https://127.0.0.1:1\n", "https://127.0.0.1:1\r\n", "https://127.0.0.\t1:1", " https://127.0.0.1:1", "https://127.0.0.1:1 ", "https://" + new string('a', 2049) })
        {
            await ExpectResourceAsync(() => store.SaveNodeAsync(null, valid with { Address = address }, _actor, "invalid-node-address", CancellationToken.None), 400, "Non-root HTTPS addresses, credentials, URI decoration, whitespace and raw controls must be rejected before opening the database.");
        }

        foreach (string? token in new string?[] { null, string.Empty, "  ", "token\n", "token\0", "non-ascii-令牌", new('t', 4097) })
        {
            await ExpectResourceAsync(() => store.SaveNodeAsync(null, valid with { RpcToken = token }, _actor, "invalid-node-token", CancellationToken.None), 400, "Creating a node requires a bounded printable ASCII token before opening the database.");
        }

        ImageInput image = new("Image", "valid.qcow2", null, "x86_64", null, true);
        foreach (string file in new[] { string.Empty, "../valid.qcow2", "sub/valid.qcow2", "sub\\valid.qcow2", "/valid.qcow2", "C:\\valid.qcow2", ".valid.qcow2", "-valid.qcow2", "has space.qcow2", "valid.raw", "valid.qcow2.exe", "valid\n.qcow2", "valid.qcow2\n", "valid.qcow2\0", new string('a', 58) + ".qcow2" })
        {
            await ExpectResourceAsync(() => store.SaveImageAsync(null, image with { File = file }, _actor, "invalid-image-file", CancellationToken.None), 400, "Catalog images must use bounded safe qcow2 basenames without controls or path syntax.");
        }

        await ExpectResourceAsync(() => store.SaveImageAsync(null, image with { Architecture = "aarch64" }, _actor, "invalid-image-architecture", CancellationToken.None), 400, "Unimplemented image architectures must be rejected before opening the database.");
        Console.WriteLine("PASS resources: unsafe node names, raw URL controls, credentials, tokens, image paths, newline edges and architectures");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        string root = Path.Combine(Path.GetTempPath(), $"kvm-resource-reg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            ControlDatabase sql = fixture.Control;
            AccessStore access = new(sql, Options.Create(new AccessOptions()));
            AuditWriter audit = new(sql);
            await access.InitializeAsync();
            await audit.InitializeAsync();
            string keys = Directory.CreateDirectory(Path.Combine(root, "keys")).FullName;
            IDataProtectionProvider protection = CreateProtection(keys);
            ClustersOptions configured = new();
            const string importedSecret = "resource-import-secret-76c9d5";
            configured.Nodes.Add("CONFIG-NODE", new ClusterNodeOptions { Address = "https://127.0.0.1:2721/", AllowSelfSignedCertificate = true, Rpc = new Control.Model.Options.RpcOptions { Token = importedSecret } });
            ResourceStore store = new(sql, protection, Options.Create(configured));
            await store.InitializeAsync();
            await VerifyImportAsync(store, sql, configured, importedSecret);
            ControlDatabase secondSql = new(fixture.ConnectionString);
            ResourceStore restarted = new(secondSql, CreateProtection(keys), Options.Create(new ClustersOptions()));
            await restarted.InitializeAsync();
            await VerifyCrudAsync(store, restarted, sql, audit, root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static async Task VerifyImportAsync(ResourceStore store, ControlDatabase sql, ClustersOptions configured, string secret)
    {
        NodeResource imported = (await store.NodesAsync()).Single();
        Assert(imported.Name == "config-node" && imported.Address == "https://127.0.0.1:2721" && imported.Revision == 1 && imported.RpcTokenConfigured && imported.Enabled && !imported.Maintenance && imported.AllowSelfSignedCertificate, "Configured nodes must import once with a normalized stable name, HTTPS authority and configured flags.");
        NodeConnection connection = await store.ConnectionByIdAsync(imported.Id);
        Assert(connection.RpcToken == secret && (await store.ConnectionsAsync()).Single().RpcToken == secret, "Only internal node connections may recover the imported RPC token.");
        string cipher = await CipherAsync(sql, imported.Id);
        Assert(cipher.Length > secret.Length && !cipher.Contains(secret, StringComparison.Ordinal), "The imported token must be protected before being stored.");
        configured.Nodes["CONFIG-NODE"].Address = "https://127.0.0.1:2722";
        configured.Nodes["CONFIG-NODE"].Rpc.Token = "must-not-overwrite-import";
        configured.Nodes.Add("LATER-NODE", new ClusterNodeOptions { Address = "https://127.0.0.1:2723", Rpc = new Control.Model.Options.RpcOptions { Token = "must-not-import-later" } });
        await store.InitializeAsync();
        NodeResource repeated = (await store.NodesAsync()).Single();
        Assert(repeated.Id == imported.Id && repeated.Address == imported.Address && repeated.Revision == 1 && (await store.ConnectionByIdAsync(imported.Id)).RpcToken == secret, "Subsequent starts must not overwrite database edits or add nodes from changed configuration.");
        Assert(await ScalarInt64Async(sql, "SELECT COUNT(*) FROM kvm_resource_settings WHERE setting_key='configured-nodes-imported'") == 1, "The import completion marker must be persisted exactly once.");
        await AssertSecretsAbsentAsync(sql, new[] { secret, "must-not-overwrite-import", "must-not-import-later" });
        await store.DeleteAsync("nodes", imported.Id, imported.Revision, _actor, "remove-import", CancellationToken.None);
        await store.InitializeAsync();
        Assert((await store.NodesAsync()).Count == 0, "Deleting every imported node must not cause configuration to be imported again on restart.");
        Console.WriteLine($"PASS resources MySQL: one-time configuration import, normalized identity, protected import tokens and no resurrection");
    }

    private static async Task VerifyCrudAsync(ResourceStore store, ResourceStore restarted, ControlDatabase sql, AuditWriter audit, string root)
    {
        RegionResource north = await store.SaveRegionAsync(null, new RegionInput("North", "Primary region"), _actor, "region-create-north", CancellationToken.None);
        RegionResource south = await store.SaveRegionAsync(null, new RegionInput("South", null), _actor, "region-create-south", CancellationToken.None);
        Assert(north.Revision == 1 && south.Description == string.Empty && north.CreatedAt.Offset == TimeSpan.Zero, "Region creation must start at revision one and use UTC timestamps with normalized optional text.");
        north = await store.SaveRegionAsync(north.Id, new RegionInput("North updated", "Updated description", north.Revision), _actor, "region-update", CancellationToken.None);
        Assert(north.Revision == 2 && (await store.RegionsAsync()).Single(region => region.Id == north.Id).Description == "Updated description", "A successful region edit must be persisted and increment its revision once.");
        long auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveRegionAsync(null, new RegionInput("NORTH UPDATED", null), _actor, "duplicate-region", CancellationToken.None), 409, "Region names must be unique without case sensitivity.");
        await ExpectResourceAsync(() => store.SaveRegionAsync(north.Id, new RegionInput("Lost edit", null, 1), _actor, "stale-region", CancellationToken.None), 409, "Stale region edits must conflict.");
        await ExpectResourceAsync(() => store.SaveRegionAsync(north.Id, new RegionInput("Zero revision", null), _actor, "zero-region", CancellationToken.None), 409, "A missing update revision must not overwrite an existing resource.");
        Assert(await AuditCountAsync(sql) == auditBefore, "Rejected duplicate and stale region edits must not emit audit events.");

        NodeGroupResource northGroup = await store.SaveGroupAsync(null, new NodeGroupInput(north.Id, "North group", "Attached to North"), _actor, "group-create-north", CancellationToken.None);
        NodeGroupResource southGroup = await store.SaveGroupAsync(null, new NodeGroupInput(null, "Unassigned group", null), _actor, "group-create-unassigned", CancellationToken.None);
        southGroup = await store.SaveGroupAsync(southGroup.Id, new NodeGroupInput(south.Id, "South group", "Moved while empty", southGroup.Revision), _actor, "group-move-empty", CancellationToken.None);
        Assert(southGroup.RegionId == south.Id && southGroup.Revision == 2 && (await store.GroupsAsync()).Count == 2, "An empty group may be assigned to a region and must persist its revision.");
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveGroupAsync(null, new NodeGroupInput(Guid.NewGuid().ToString("N"), "Missing region", null), _actor, "group-missing-region", CancellationToken.None), 400, "Groups must reference an existing region.");
        await ExpectResourceAsync(() => store.SaveGroupAsync(null, new NodeGroupInput(south.Id, "NORTH GROUP", null), _actor, "group-duplicate", CancellationToken.None), 409, "Group names must be unique across regions without case sensitivity.");
        await ExpectResourceAsync(() => store.SaveGroupAsync(southGroup.Id, new NodeGroupInput(south.Id, "Stale group", null, 1), _actor, "group-stale", CancellationToken.None), 409, "Stale group edits must conflict.");
        Assert(await AuditCountAsync(sql) == auditBefore, "Failed group relationship and revision checks must not emit audit events.");

        const string firstSecret = "resource-created-secret-a5e97e";
        const string rotatedSecret = "resource-rotated-secret-c7b28d";
        const string rejectedSecret = "resource-rejected-secret-e108ac";
        NodeInput validNode = new("NODE-A", "Primary node", "https://127.0.0.1:2724/", north.Id, northGroup.Id, true, false, true, firstSecret);
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveNodeAsync(null, validNode with { RegionId = south.Id }, _actor, "node-region-mismatch", CancellationToken.None), 400, "A node and its group must share the same region.");
        await ExpectResourceAsync(() => store.SaveNodeAsync(null, validNode with { RegionId = null }, _actor, "node-null-region-mismatch", CancellationToken.None), 400, "A missing node region must not bypass its group's region restriction.");
        await ExpectResourceAsync(() => store.SaveNodeAsync(null, validNode with { GroupId = Guid.NewGuid().ToString("N") }, _actor, "node-missing-group", CancellationToken.None), 400, "Nodes must reference an existing group.");
        await ExpectResourceAsync(() => store.SaveNodeAsync(null, validNode with { RegionId = Guid.NewGuid().ToString("N"), GroupId = null }, _actor, "node-missing-region", CancellationToken.None), 400, "Ungrouped nodes must still reference an existing region.");
        Assert(await AuditCountAsync(sql) == auditBefore && (await store.NodesAsync()).Count == 0, "Rejected node associations must neither persist nodes nor emit audit events.");
        NodeResource node = await store.SaveNodeAsync(null, validNode, _actor, "node-create", CancellationToken.None);
        NodeResource disabled = await store.SaveNodeAsync(null, validNode with { Name = "NODE-DISABLED", DisplayName = "Disabled node", RegionId = south.Id, GroupId = null, Enabled = false, Maintenance = true }, _actor, "node-create-disabled", CancellationToken.None);
        Assert(node.Name == "node-a" && node.Revision == 1 && node.RpcTokenConfigured && node.LastCheck is null && (await store.NodesAsync()).Count == 2, "Nodes must use a stable normalized identity and expose only token configuration state.");
        Assert((await store.ConnectionsAsync()).Single().Name == node.Name, "Disabled nodes must remain in the directory while being absent from the RPC connection projection.");
        await ExpectResourceAsync(() => store.SaveNodeAsync(null, validNode with { Name = "node-a" }, _actor, "node-duplicate", CancellationToken.None), 409, "Stable node identity must be unique without case sensitivity.");
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveGroupAsync(northGroup.Id, new NodeGroupInput(south.Id, "North group", null, northGroup.Revision), _actor, "group-move-assigned", CancellationToken.None), 409, "A populated group must not change region behind its nodes.");
        Assert((await store.GroupsAsync()).Single(group => group.Id == northGroup.Id).RegionId == north.Id && await AuditCountAsync(sql) == auditBefore, "Rejected group moves must preserve associations and emit no event.");

        ImageResource image = await store.SaveImageAsync(null, new ImageInput("Ubuntu", "ubuntu-24.04.qcow2", "Linux", "x86_64", "Approved metadata", true), _actor, "image-create", CancellationToken.None);
        image = await store.SaveImageAsync(image.Id, new ImageInput("Ubuntu updated", new string('a', 57) + ".qcow2", null, "x86_64", null, false, image.Revision), _actor, "image-update", CancellationToken.None);
        Assert(image.Revision == 2 && image.File.Length == 63 && image.OsFamily == string.Empty && image.Description == string.Empty && !image.Enabled && (await store.ImagesAsync()).Single().Id == image.Id, "Image updates must support the safe basename boundary, optional text and disabled metadata.");
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveImageAsync(null, new ImageInput("Duplicate file", image.File, null, "x86_64", null, true), _actor, "image-duplicate", CancellationToken.None), 409, "An image file must not appear twice in the catalog.");
        await ExpectResourceAsync(() => store.SaveImageAsync(image.Id, new ImageInput("Stale image", "stale.qcow2", null, "x86_64", null, true, 1), _actor, "image-stale", CancellationToken.None), 409, "A stale image edit must not overwrite catalog metadata.");
        Assert(await AuditCountAsync(sql) == auditBefore, "Duplicate and stale image edits must not emit audit events.");

        await VerifyConcurrentEditsAsync(store, restarted, sql, north);
        node = await VerifyTokensAndChecksAsync(store, restarted, sql, node, firstSecret, rotatedSecret, rejectedSecret);
        await VerifyAuditRollbackAsync(store, sql, node, rejectedSecret);
        await AssertSecretsAbsentAsync(sql, new[] { firstSecret, rotatedSecret, rejectedSecret });
        IReadOnlyList<AuditEventResponse> events = await audit.ListAsync(100);
        string nodeJson = JsonSerializer.Serialize(await store.NodesAsync(), _json);
        string auditJson = JsonSerializer.Serialize(events, _json);
        string currentCipher = await CipherAsync(sql, node.Id);
        Assert(new[] { firstSecret, rotatedSecret, rejectedSecret, currentCipher }.All(secret => !nodeJson.Contains(secret, StringComparison.Ordinal) && !auditJson.Contains(secret, StringComparison.Ordinal)), "Neither plaintext nor encrypted RPC credentials may appear in node DTOs or audit responses.");
        AuditEventResponse created = events.Single(entry => entry.CorrelationId == "node-create");
        Assert(created.ActorId == _actor.Id && created.Action == "node.create" && created.Target == node.Id && created.Node == node.Name && created.Outcome == "succeeded" && created.Changes?.GetProperty("after").GetProperty("rpcTokenReplaced").GetBoolean() == true, "Successful resource events must retain actor, target, correlation, outcome and a non-secret credential-change flag.");
        await VerifyDeletesAsync(store, sql, root, node, disabled, northGroup, southGroup, image, north.Id, south);
        Console.WriteLine($"PASS resources MySQL: directory CRUD, region/group consistency, FK restrictions, revisions, concurrent edits, protected secrets, checks and atomic audit");
    }

    private static async Task VerifyConcurrentEditsAsync(ResourceStore store, ResourceStore other, ControlDatabase sql, RegionResource before)
    {
        long auditBefore = await AuditCountAsync(sql);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] attempts = Enumerable.Range(0, 16).Select(async index =>
        {
            await start.Task;
            try
            {
                ResourceStore writer = index % 2 == 0 ? store : other;
                await writer.SaveRegionAsync(before.Id, new RegionInput($"North writer {index}", $"Writer {index}", before.Revision), _actor, $"concurrent-region-{index}", CancellationToken.None);
                return true;
            }
            catch (ResourceException exception) when (exception.StatusCode == 409)
            {
                return false;
            }
        }).ToArray();
        start.SetResult();
        bool[] results = await Task.WhenAll(attempts);
        RegionResource after = (await store.RegionsAsync()).Single(region => region.Id == before.Id);
        Assert(results.Count(result => result) == 1 && after.Revision == before.Revision + 1 && after.Name.StartsWith("North writer ", StringComparison.Ordinal), "Sixteen edits using one revision across two stores must have exactly one winner and one revision increment.");
        Assert(await AuditCountAsync(sql) == auditBefore + 1, "Concurrent stale conflicts must leave exactly the winning edit's audit event.");
    }

    private static async Task<NodeResource> VerifyTokensAndChecksAsync(ResourceStore store, ResourceStore restarted, ControlDatabase sql, NodeResource node, string firstSecret, string rotatedSecret, string rejectedSecret)
    {
        using NodeRegistry registry = new(store, NullLogger<NodeRegistry>.Instance);
        await registry.RefreshAsync();
        Assert(registry.TryGetNode("NODE-A", out NodeConnection? initial) && initial?.RpcToken == firstSecret && !initial.Maintenance && !registry.TryGetNode("NODE-DISABLED", out _), "Registry snapshots must compare names without case sensitivity and exclude disabled nodes.");
        Assert((await restarted.ConnectionByIdAsync(node.Id)).RpcToken == firstSecret, "A new data-protection provider using the persisted key directory must decrypt existing tokens.");
        string firstCipher = await CipherAsync(sql, node.Id);
        Assert(!firstCipher.Contains(firstSecret, StringComparison.Ordinal), "Newly created credentials must be encrypted in the database.");
        NodeCheckResult check = new(DateTimeOffset.UtcNow, true, "reachable", "RPC and inventory available", null, "inventory-host", "test-agent", true);
        await store.SaveCheckAsync(node.Id, node.Revision, check, _actor, "node-check-current", CancellationToken.None);
        NodeResource checkedNode = (await store.NodesAsync()).Single(item => item.Id == node.Id);
        Assert(checkedNode.LastCheck == check && checkedNode.Revision == node.Revision, "A node check must persist optional probe metadata without advancing the configuration revision.");
        long checkedRevision = node.Revision;
        foreach (string? blank in new string?[] { null, string.Empty, " \t " })
        {
            node = await store.SaveNodeAsync(node.Id, NodeInputFor(node) with { Name = "ignored-rename", DisplayName = "Edited node", Maintenance = true, Address = "https://127.0.0.1:2725", RpcToken = blank }, _actor, $"node-blank-token-{node.Revision}", CancellationToken.None);
            Assert(node.Name == "node-a" && node.RpcTokenConfigured && node.LastCheck is null && await CipherAsync(sql, node.Id) == firstCipher && (await store.ConnectionByIdAsync(node.Id)).RpcToken == firstSecret, "Null, empty and whitespace token edits must preserve the existing cipher while keeping stable node identity and clearing stale checks.");
        }

        await registry.RefreshAsync();
        Assert(registry.TryGetNode("NODE-A", out NodeConnection? edited) && edited?.Maintenance == true && edited.Address == node.Address && edited.RpcToken == firstSecret, "Registry refresh must publish current maintenance, address and credentials together.");
        long auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveCheckAsync(node.Id, checkedRevision, check, _actor, "node-check-stale", CancellationToken.None), 409, "A check started against an old configuration revision must not be persisted.");
        Assert((await store.NodesAsync()).Single(item => item.Id == node.Id).LastCheck is null && await AuditCountAsync(sql) == auditBefore, "A stale check must leave neither probe data nor an audit event.");
        NodeCheckResult unavailable = new(DateTimeOffset.UtcNow, false, "unavailable", "Probe unavailable", null, null, null, false);
        await store.SaveCheckAsync(node.Id, node.Revision, unavailable, _actor, "node-check-unavailable", CancellationToken.None);
        Assert((await store.NodesAsync()).Single(item => item.Id == node.Id).LastCheck == unavailable, "Unreachable probes must preserve absent optional latency, host and version fields.");
        NodeResource beforeRotation = node;
        node = await store.SaveNodeAsync(node.Id, NodeInputFor(node) with { RpcToken = rotatedSecret, Maintenance = false, AllowSelfSignedCertificate = false }, _actor, "node-rotate-token", CancellationToken.None);
        Assert(node.Revision == beforeRotation.Revision + 1 && (await restarted.ConnectionByIdAsync(node.Id)).RpcToken == rotatedSecret && await CipherAsync(sql, node.Id) != firstCipher, "Token rotation must persist a new protected value decryptable after provider restart.");
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.SaveNodeAsync(node.Id, NodeInputFor(beforeRotation) with { RpcToken = rejectedSecret }, _actor, "node-stale-token", CancellationToken.None), 409, "Stale edits must not rotate or replace current node credentials.");
        Assert((await store.ConnectionByIdAsync(node.Id)).RpcToken == rotatedSecret && await AuditCountAsync(sql) == auditBefore, "A rejected token replacement must preserve credentials and emit no event.");
        node = await store.SaveNodeAsync(node.Id, NodeInputFor(node) with { Enabled = false }, _actor, "node-disable", CancellationToken.None);
        await registry.RefreshAsync();
        Assert(!registry.TryGetNode("node-a", out _) && registry.GetNodes().Count == 0 && (await store.NodesAsync()).Count == 2, "Disabling a node must remove it from RPC resolution while retaining directory metadata.");
        node = await store.SaveNodeAsync(node.Id, NodeInputFor(node) with { Enabled = true }, _actor, "node-enable", CancellationToken.None);
        await registry.RefreshAsync();
        Assert(registry.TryGetNode("NODE-A", out NodeConnection? enabled) && enabled?.RpcToken == rotatedSecret && !enabled.Maintenance && !enabled.AllowSelfSignedCertificate, "Re-enabling a node must publish its latest credentials and TLS policy.");
        return node;
    }

    private static async Task VerifyAuditRollbackAsync(ResourceStore store, ControlDatabase sql, NodeResource node, string rejectedSecret)
    {
        long auditBefore = await AuditCountAsync(sql);
        string cipherBefore = await CipherAsync(sql, node.Id);
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "kvm_resource_audit_suspended");

        try
        {
            await ExpectExceptionAsync<DbException>(() => store.SaveNodeAsync(node.Id, NodeInputFor(node) with { DisplayName = "Must roll back", RpcToken = rejectedSecret }, _actor, "audit-unavailable-update", CancellationToken.None), "A failed audit INSERT must fail the resource transaction.");
            await ExpectExceptionAsync<DbException>(() => store.SaveRegionAsync(null, new RegionInput("Must roll back audit", null), _actor, "audit-unavailable-create", CancellationToken.None), "An unaudited resource creation must not commit.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "kvm_resource_audit_suspended", "audit_events");
        }

        NodeResource unchanged = (await store.NodesAsync()).Single(item => item.Id == node.Id);
        Assert(unchanged.Revision == node.Revision && unchanged.DisplayName == node.DisplayName && await CipherAsync(sql, node.Id) == cipherBefore, "Audit persistence failure must roll back resource edits, revisions and encrypted credentials together.");
        Assert((await store.RegionsAsync()).All(region => region.Name != "Must roll back audit") && await AuditCountAsync(sql) == auditBefore, "Audit persistence failure must leave neither a created resource nor an event.");
        await ExpectExceptionAsync<ArgumentException>(() => store.SaveRegionAsync(null, new RegionInput("Invalid audit rollback", null), _actor, string.Empty, CancellationToken.None), "Invalid audit metadata must also roll back a resource write.");
        Assert((await store.RegionsAsync()).All(region => region.Name != "Invalid audit rollback") && await AuditCountAsync(sql) == auditBefore, "Audit validation failure must not commit a partially audited resource.");
    }

    private static async Task VerifyDeletesAsync(ResourceStore store, ControlDatabase sql, string root, NodeResource node, NodeResource disabled, NodeGroupResource northGroup, NodeGroupResource southGroup, ImageResource image, string northId, RegionResource south)
    {
        RegionResource north = (await store.RegionsAsync()).Single(region => region.Id == northId);
        long auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.DeleteAsync("regions", north.Id, north.Revision, _actor, "delete-referenced-region", CancellationToken.None), 409, "A referenced region must be protected by foreign-key restrictions.");
        await ExpectResourceAsync(() => store.DeleteAsync("node-groups", northGroup.Id, northGroup.Revision, _actor, "delete-referenced-group", CancellationToken.None), 409, "A group with a node must be protected by foreign-key restrictions.");
        await ExpectResourceAsync(() => store.DeleteAsync("nodes", node.Id, node.Revision - 1, _actor, "delete-stale-node", CancellationToken.None), 409, "A stale node deletion must conflict.");
        await ExpectResourceAsync(() => store.DeleteAsync("images", image.Id, image.Revision - 1, _actor, "delete-stale-image", CancellationToken.None), 409, "A stale image deletion must conflict.");
        await ExpectResourceAsync(() => store.DeleteAsync("node-groups", southGroup.Id, southGroup.Revision - 1, _actor, "delete-stale-group", CancellationToken.None), 409, "A stale group deletion must conflict.");
        await ExpectResourceAsync(() => store.DeleteAsync("regions", north.Id, north.Revision - 1, _actor, "delete-stale-region", CancellationToken.None), 409, "A stale region deletion must conflict.");
        await ExpectResourceAsync(() => store.DeleteAsync("nodes", Guid.NewGuid().ToString("N"), 1, _actor, "delete-missing-node", CancellationToken.None), 404, "Deleting a missing resource must report not found.");
        await ExpectResourceAsync(() => store.DeleteAsync("nodes; DROP TABLE kvm_nodes", node.Id, node.Revision, _actor, "delete-invalid-kind", CancellationToken.None), 404, "Unknown resource kinds must never be interpolated into SQL.");
        Assert(await AuditCountAsync(sql) == auditBefore, "Referenced, stale, absent and invalid deletions must emit no events.");
        await store.DeleteAsync("node-groups", southGroup.Id, southGroup.Revision, _actor, "delete-empty-group", CancellationToken.None);
        auditBefore = await AuditCountAsync(sql);
        await ExpectResourceAsync(() => store.DeleteAsync("regions", south.Id, south.Revision, _actor, "delete-region-direct-node", CancellationToken.None), 409, "An ungrouped disabled node must still prevent deletion of its region.");
        Assert(await AuditCountAsync(sql) == auditBefore, "A direct node-region foreign-key conflict must emit no event.");

        string backing = Directory.CreateDirectory(Path.Combine(root, "host-backing")).FullName;
        string imagePath = Path.Combine(backing, image.File);
        string vmDirectory = Directory.CreateDirectory(Path.Combine(backing, node.Name)).FullName;
        string diskPath = Path.Combine(vmDirectory, "disk.qcow2");
        await File.WriteAllTextAsync(imagePath, "physical image sentinel");
        await File.WriteAllTextAsync(diskPath, "physical VM disk sentinel");
        auditBefore = await AuditCountAsync(sql);
        await store.DeleteAsync("images", image.Id, image.Revision, _actor, "delete-image-metadata", CancellationToken.None);
        await store.DeleteAsync("nodes", node.Id, node.Revision, _actor, "delete-node-metadata", CancellationToken.None);
        Assert(File.Exists(imagePath) && await File.ReadAllTextAsync(imagePath) == "physical image sentinel" && File.Exists(diskPath) && await File.ReadAllTextAsync(diskPath) == "physical VM disk sentinel", "Directory deletion must preserve physical image and VM disk sentinels.");
        Assert((await store.ImagesAsync()).Count == 0 && (await store.NodesAsync()).All(item => item.Id != node.Id) && await AuditCountAsync(sql) == auditBefore + 2, "Metadata deletions must remove only their directory rows and commit one event each.");
        await ExpectResourceAsync(() => store.ConnectionByIdAsync(node.Id), 404, "A deleted node must no longer resolve credentials.");
        await ExpectResourceAsync(() => store.DeleteAsync("images", image.Id, image.Revision, _actor, "delete-image-again", CancellationToken.None), 404, "A repeated metadata deletion must not silently succeed.");
        await store.DeleteAsync("node-groups", northGroup.Id, northGroup.Revision, _actor, "delete-north-group", CancellationToken.None);
        await store.DeleteAsync("regions", north.Id, north.Revision, _actor, "delete-north-region", CancellationToken.None);
        await store.DeleteAsync("nodes", disabled.Id, disabled.Revision, _actor, "delete-disabled-node", CancellationToken.None);
        await store.DeleteAsync("regions", south.Id, south.Revision, _actor, "delete-south-region", CancellationToken.None);
        Assert((await store.RegionsAsync()).Count == 0 && (await store.GroupsAsync()).Count == 0 && (await store.NodesAsync()).Count == 0 && (await store.ConnectionsAsync()).Count == 0 && (await store.ImagesAsync()).Count == 0, "Deleting dependencies in order must leave an empty directory and connection projection.");
        Console.WriteLine($"PASS resources MySQL: restrictive foreign keys, stale deletes, metadata-only image/node removal and audit-free conflicts");
    }

    private static NodeInput NodeInputFor(NodeResource node)
    {
        return new(node.Name, node.DisplayName, node.Address, node.RegionId, node.GroupId, node.Enabled, node.Maintenance, node.AllowSelfSignedCertificate, null, node.Revision);
    }

    private static IDataProtectionProvider CreateProtection(string directory)
    {
        return DataProtectionProvider.Create(new DirectoryInfo(directory), builder => builder.SetApplicationName("KvmControl.ResourceRegression"));
    }

    private static async Task AssertSecretsAbsentAsync(ControlDatabase sql, IReadOnlyList<string> secrets)
    {
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        foreach (string table in new[] { "kvm_resource_settings", "kvm_regions", "kvm_node_groups", "kvm_nodes", "kvm_image_catalog", "audit_events" })
        {
            await using DbCommand command = TestSql.Command(connection, null, $"SELECT * FROM {table}");
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                for (int index = 0; index < reader.FieldCount; index++)
                {
                    string value = Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture) ?? string.Empty;
                    Assert(secrets.All(secret => !value.Contains(secret, StringComparison.Ordinal)), "Resource and audit database columns must never contain plaintext RPC token markers.");
                }
            }
        }
    }

    private static async Task<string> CipherAsync(ControlDatabase sql, string id)
    {
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        await using DbCommand command = TestSql.Command(connection, null, "SELECT rpc_token_cipher FROM kvm_nodes WHERE id=@id", ("id", id));
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> AuditCountAsync(ControlDatabase sql)
    {
        return await ScalarInt64Async(sql, "SELECT COUNT(*) FROM audit_events");
    }

    private static async Task<long> ScalarInt64Async(ControlDatabase sql, string statement)
    {
        await using DbConnection connection = await TestSql.OpenAsync(sql);
        await using DbCommand command = TestSql.Command(connection, null, statement);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task ExpectResourceAsync(Func<Task> action, int statusCode, string message)
    {
        try
        {
            await action();
        }
        catch (ResourceException exception) when (exception.StatusCode == statusCode)
        {
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"{message} Expected resource status {statusCode} but received {exception.GetType().Name}.", exception);
        }

        throw new InvalidOperationException($"{message} No error was raised.");
    }

    private static async Task ExpectCancelledReadAsync<TReply>(Func<AsyncUnaryCall<TReply>> createCall)
    {
        await ExpectRpcAsync(
            async () =>
            {
                using AsyncUnaryCall<TReply> call = createCall();
                await call.ResponseAsync;
            },
            StatusCode.Cancelled,
            "An approved maintenance read must reach the already-cancelled transport rather than being blocked by node policy.");
    }

    private static async Task ExpectRpcAsync(Func<Task> action, StatusCode statusCode, string message)
    {
        try
        {
            await action();
        }
        catch (RpcException exception) when (exception.StatusCode == statusCode)
        {
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"{message} Expected RPC status {statusCode} but received {exception.GetType().Name}.", exception);
        }

        throw new InvalidOperationException($"{message} No error was raised.");
    }

    private static void ExpectRpc(Action action, StatusCode statusCode, string message)
    {
        try
        {
            action();
        }
        catch (RpcException exception) when (exception.StatusCode == statusCode)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static async Task ExpectExceptionAsync<TException>(Func<Task> action, string message)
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
        catch (Exception exception)
        {
            throw new InvalidOperationException($"{message} Received {exception.GetType().Name}.", exception);
        }

        throw new InvalidOperationException($"{message} No error was raised.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class MutableNodeRegistry : INodeRegistry
    {
        public NodeConnection? Connection { get; set; }

        public IReadOnlyList<NodeConnection> GetNodes()
        {
            return Connection is null ? [] : [Connection];
        }

        public bool TryGetNode(string name, out NodeConnection? connection)
        {
            connection = Connection;
            if (connection is not null && string.Equals(connection.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            connection = null;
            return false;
        }
    }
}

using Control.Data.Context;
using Control.Images;
using Control.Ipam;
using Control.Model.Options;
using Control.Resources;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

public static class IpamRegressionTests
{
    private const string _password = "Ipam-regression-password-11ab";
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static async Task RunIpamRegressionTestsAsync()
    {
        VerifyIpv4();
        VerifyUuidMaterialization();
        await DatabaseFixture.RunAsync("IPAM durable provisioning", RunDatabaseAsync, control: true);
    }

    private static void VerifyIpv4()
    {
        IpamIpv4Cidr wide = IpamIpv4.ParseCidr("0.0.0.0/0");
        Assert(wide.Network == 0 && wide.Broadcast == uint.MaxValue && wide.Contains(uint.MaxValue), "/0 must use bounded arithmetic, never host enumeration.");
        IpamIpv4Cidr cidr = IpamIpv4.ParseCidr("192.0.2.0/24");
        Assert(cidr.IsUsable(IpamIpv4.Parse("192.0.2.1")) && !cidr.IsUsable(IpamIpv4.Parse("192.0.2.0")) && !cidr.IsUsable(IpamIpv4.Parse("192.0.2.255")), "Network and broadcast addresses must not be assignable.");
        Assert(wide.Overlaps(cidr) && cidr.Overlaps(IpamIpv4.ParseCidr("192.0.2.128/25")) && !cidr.Overlaps(IpamIpv4.ParseCidr("192.0.3.0/24")), "Overlap arithmetic must cover containment and adjacent nonoverlap.");
        Assert(IpamIpv4.Format(uint.MaxValue) == "255.255.255.255" && IpamIpv4.Parse("255.255.255.255") == uint.MaxValue, "IPv4 conversion must preserve the unsigned upper boundary.");
        foreach (string address in new[] { "127.1", "010.0.0.1", "0x7f.0.0.1", "1.2.3.256", "1.2.3.-1", "1.2.3.4 ", " 1.2.3.4", "1.2.3.4\n", "1.2.3.4/24", "::1" })
        {
            ExpectInvalid(() => IpamIpv4.Parse(address));
        }

        foreach (string network in new[] { "192.0.2.1/24", "192.0.2.0/31", "192.0.2.0/32", "192.0.2.0/033", "192.0.2.0/-1", "192.0.2.0/24\n" })
        {
            ExpectInvalid(() => IpamIpv4.ParseCidr(network));
        }

        foreach (string reserved in new[] { "0.0.0.1", "127.0.0.1", "169.254.1.1", "224.0.0.1", "255.255.255.255" })
        {
            Assert(!wide.IsUsable(IpamIpv4.Parse(reserved)), "Nonunicast, loopback and link-local addresses must remain unavailable even in /0.");
        }

        IpamCreationIntent safe = new("i", "c", "u", "n", "node", "agent", "vm", "actor", "actor", "image", "hash", "mac", null, null, "fingerprint", "reserved", null, "correlation", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { ProtectedRequest = "SECRET-CIPHERTEXT" };
        Assert(!JsonSerializer.Serialize(safe, _json).Contains("SECRET-CIPHERTEXT", StringComparison.Ordinal), "Protected durable request material must never appear in an HTTP JSON response.");
        Console.WriteLine("PASS IPAM: bounded /0 arithmetic, canonical IPv4, overlaps, reserved address exclusions and request secrecy");
    }

    private static void VerifyUuidMaterialization()
    {
        MethodInfo read = typeof(IpamStore).GetMethod("ReadUuid", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing durable UUID conversion.");
        Guid expected = Guid.Parse("ABCDEFAB-1234-4234-8234-ABCDEFABCDEF");
        Assert((string?)read.Invoke(null, [expected]) == expected.ToString("D"), "MySQL CHAR(36) Guid values must become canonical UUID text.");
        Assert((string?)read.Invoke(null, [expected.ToString("D").ToUpperInvariant()]) == expected.ToString("D"), "Uppercase MySQL UUID text must materialize as the same canonical UUID.");
        foreach (object invalid in new object[] { Guid.Empty, Guid.Empty.ToString("D"), "not-a-uuid", DBNull.Value, 123 })
        {
            bool rejected = false;
            try
            {
                read.Invoke(null, [invalid]);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException or ResourceException)
            {
                rejected = true;
            }

            Assert(rejected, "Unexpected or empty durable UUID values must fail closed.");
        }

        Console.WriteLine("PASS IPAM: MySQL UUID values preserve canonical identities and reject invalid storage values");
    }

    private static async Task RunDatabaseAsync(DatabaseFixture fixture)
    {
        ControlDatabase sql = fixture.Control;
        AccessStore access = new(sql, Options.Create(new AccessOptions { BootstrapUserName = "root", BootstrapPassword = _password }));
        await access.InitializeAsync();
        AdminActor admin = (await access.LoginAsync("root", _password, "ipam-root") ?? throw new InvalidOperationException("Expected bootstrap login.")).Actor;
        IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
        ResourceStore resources = new(sql, protection, Options.Create(new ClustersOptions()));
        await resources.InitializeAsync();
        NodeResource node = await resources.SaveNodeAsync(null, new NodeInput("ipam-node", "IPAM test node", "https://127.0.0.1:1", null, null, true, false, false, "test-rpc-token"), admin, "ipam-setup", CancellationToken.None);
        string agent = Guid.NewGuid().ToString("D");
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_node_agents(node_id,agent_id) VALUES(@node,@agent)", CancellationToken.None, ("node", node.Id), ("agent", agent));
        }

        ImageArtifactStore images = new(sql, access, resources, Options.Create(new ImageArtifactOptions()));
        await images.InitializeAsync();
        string imageId = Guid.NewGuid().ToString("N");
        string hash = new('a', 64);
        ImageVersion version = new(imageId, "IPAM regression image", "linux", "x86_64", hash, 1048576, 1073741824, "img_" + imageId + ".qcow2", ImageVersionStatus.Ready, true, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        ImageNodeReplica replica = new(imageId, node.Id, node.Name, agent, version.FileName, hash, version.SizeBytes, version.VirtualSizeBytes, ImageReplicaStatus.Ready, "test-file-identity", "test-v1", 1, DateTimeOffset.UtcNow);
        await using (DbConnection connection = await TestSql.OpenAsync(sql))
        {
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_image_versions(version_id,enabled,state,revision,payload,created_at,updated_at) VALUES(@id,TRUE,'Ready',1,@payload,@now,@now)", CancellationToken.None, ("id", imageId), ("payload", JsonSerializer.Serialize(version, _json)), ("now", DateTime.UtcNow));
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_image_replicas(version_id,node_id,agent_id,state,revision,payload,observed_at) VALUES(@id,@node,@agent,'Ready',1,@payload,@now)", CancellationToken.None, ("id", imageId), ("node", node.Id), ("agent", agent), ("payload", JsonSerializer.Serialize(replica, _json)), ("now", DateTime.UtcNow));
        }

        IpamStore store = new(sql, access, protection, Options.Create(new IpamOptions()));
        await store.InitializeAsync();
        ControlDatabase secondSql = new(fixture.ConnectionString);
        AccessStore secondAccess = new(secondSql, Options.Create(new AccessOptions()));
        IpamStore second = new(secondSql, secondAccess, protection, Options.Create(new IpamOptions()));
        await second.InitializeAsync();
        IpamPoolInput input = new("Regression pool", "192.0.2.0/24", "192.0.2.1", ["192.0.2.53"], ["example.test"], true, [new IpamNodeBindingInput(node.Id, "br0")]);
        IpamPool pool = await store.SavePoolAsync(null, input, admin, "pool-create");
        await ExpectResourceAsync(() => store.SavePoolAsync(null, input with { Cidr = "192.0.2.128/25", Gateway = "192.0.2.129" }, admin, "pool-overlap"), 409);
        await ExpectResourceAsync(() => store.RegisterAddressesAsync(pool.Id, new IpamAddressRegistration(["192.0.2.0"], pool.Revision), admin, "network-address"), 400);
        await ExpectResourceAsync(() => store.RegisterAddressesAsync(pool.Id, new IpamAddressRegistration(["192.0.2.255"], pool.Revision), admin, "broadcast-address"), 400);
        await ExpectResourceAsync(() => store.RegisterAddressesAsync(pool.Id, new IpamAddressRegistration(["192.0.2.1"], pool.Revision), admin, "gateway-address"), 400);
        await store.RegisterAddressesAsync(pool.Id, new IpamAddressRegistration(["192.0.2.10"], pool.Revision), admin, "register-address");
        await ExpectResourceAsync(() => store.EnsureNotInManagedPoolAsync("192.0.2.50/24"), 409);
        await store.EnsureNotInManagedPoolAsync("198.51.100.50/24");
        IpamCreateReservation request = new(node.Id, node.Name, agent, "ipam-vm", imageId, hash, "02:00:00:00:00:01", new string('b', 64), "same-key", "{\"password\":\"SENSITIVE-REQUEST\"}", pool.Id, "br0");
        IpamCreationIntent[] repeated = await Task.WhenAll(store.ReserveCreationAsync(request, admin, "reserve-a"), second.ReserveCreationAsync(request, admin, "reserve-b"));
        IpamCreationIntent intent = repeated[0];
        Assert(repeated[0].Id == repeated[1].Id && repeated[0].PlannedUuid == repeated[1].PlannedUuid && intent.Network?.Address == "192.0.2.10", "Two Control instances must share one durable actor/node/action/key reservation and address.");
        Assert(Guid.TryParseExact(intent.PlannedUuid, "D", out Guid planned) && planned != Guid.Empty, "Creation reads must preserve the canonical planned VM UUID in MySQL storage.");
        Assert((await second.FindByVmAsync(node.Id, intent.PlannedUuid))?.PlannedUuid == intent.PlannedUuid && (await store.BindingAsync(intent.BindingId!, admin)).PlannedUuid == intent.PlannedUuid, "Intent lookup and joined binding reads must materialize the same UUID when loaded through MySQL.");
        Assert(!intent.ProtectedRequest!.Contains("SENSITIVE-REQUEST", StringComparison.Ordinal) && store.UnprotectRequest(intent).FinalRequestJson.Contains("SENSITIVE-REQUEST", StringComparison.Ordinal), "Durable sensitive host input must be encrypted but recoverable under the same protection provider.");
        await ExpectResourceAsync(() => second.ReserveCreationAsync(request with { RequestFingerprint = new string('c', 64) }, admin, "fingerprint-conflict"), 409);
        await ExpectResourceAsync(() => second.ReserveCreationAsync(request with { IdempotencyKey = "no-free-address", Name = "another-vm" }, admin, "no-free"), 409);
        IpamPool current = await store.PoolAsync(pool.Id, admin);
        Assert(current.AvailableAddresses == 0 && current.OccupiedAddresses == 1, "Reservation must atomically remove the address from availability.");
        IpamPool renamed = await store.SavePoolAsync(pool.Id, input with { Name = "Renamed regression pool", Revision = current.Revision }, admin, "pool-rename");
        IpamPool persisted = await second.PoolAsync(pool.Id, admin);
        Assert(renamed.Name == "Renamed regression pool" && renamed.Revision == current.Revision + 1 && persisted.Name == renamed.Name && persisted.Revision == renamed.Revision, "A successful pool update must persist its name and increment its revision across Control instances.");
        Assert(persisted.NodeBindings.SequenceEqual(current.NodeBindings) && persisted.NodeBindings.Count == 1 && persisted.OccupiedAddresses == 1 && persisted.AvailableAddresses == 0, "Updating a pool must retain its existing node/bridge association and occupied address.");
        await ExpectResourceAsync(() => second.SavePoolAsync(pool.Id, input with { Revision = current.Revision }, admin, "pool-stale-update"), 409);
        current = persisted;
        await ExpectResourceAsync(() => store.SavePoolAsync(pool.Id, input with { Revision = current.Revision, NodeBindings = [] }, admin, "occupied-association"), 409);
        bool[] dispatch = await Task.WhenAll(store.MarkDispatchedAsync(intent.Id), second.MarkDispatchedAsync(intent.Id));
        Assert(dispatch.Count(won => won) == 1, "Only one instance may win the durable initial dispatch transition.");
        await store.QuarantineAsync(intent.Id);
        Assert(!(await second.MarkDispatchedAsync(intent.Id)), "Quarantine is occupancy, not replay authorization.");
        await ExpectResourceAsync(() => store.BindAsync(intent.Id, new IpamCreationProof(intent.CreationId, intent.PlannedUuid, agent, intent.Mac, hash, intent.Network!.Address, true, true, "wrong-bridge")), 409);
        await store.BindAsync(intent.Id, new IpamCreationProof(intent.CreationId, intent.PlannedUuid, agent, intent.Mac, hash, intent.Network!.Address, true, true, "br0"));
        await ExpectResourceAsync(() => store.ReleaseConfirmedAsync(intent.BindingId!, new IpamReleaseProof(intent.CreationId, intent.PlannedUuid, agent, true, true, false)), 409);
        Assert((await store.PoolAsync(pool.Id, admin)).AvailableAddresses == 0, "Missing static configuration cleanup evidence must never free the address.");
        await store.ReleaseConfirmedAsync(intent.BindingId!, new IpamReleaseProof(intent.CreationId, intent.PlannedUuid, agent, true, true, true));
        await second.ReleaseConfirmedAsync(intent.BindingId!, new IpamReleaseProof(intent.CreationId, intent.PlannedUuid, agent, true, true, true));
        Assert((await store.PoolAsync(pool.Id, admin)).AvailableAddresses == 1 && (await store.BindingAsync(intent.BindingId!, admin)).State == "released", "Release must be idempotent and retain an identity-bound tombstone.");
        long retainedRevision = (await store.PoolAsync(pool.Id, admin)).Revision;
        await ExpectResourceAsync(() => store.DeletePoolAsync(pool.Id, retainedRevision, admin, "retain-pool-history"), 409);
        await VerifyScopedAccountAsync(store, secondSql, access, protection, node, pool, request, intent, admin);
        await VerifyAuditRollbackAsync(store, sql, pool.Id, admin);
        Console.WriteLine("PASS IPAM: independent migrations, pool overlap/exclusions, two-instance reservation/dispatch, fingerprint, unknown occupancy, NIC proof, cleanup proof and tombstones");
    }

    private static async Task VerifyScopedAccountAsync(IpamStore store, ControlDatabase sql, AccessStore access, IDataProtectionProvider protection, NodeResource node, IpamPool pool, IpamCreateReservation request, IpamCreationIntent original, AdminActor admin)
    {
        AdminUserResponse user = await access.CreateUserAsync(new CreateAdminUserInput("ipam-operator", "IPAM operator", "ipam-regression-password-1", "operator", true, false, [node.Name.ToUpperInvariant()]) { AllIpPools = false, IpPoolIds = [pool.Id], AllImageVersions = false, ImageVersionIds = [request.ImageVersionId] }, admin, "scope-account");
        AdminActor actor = (await access.GetActorAsync(user.Id))!;
        IpamPage<IpamPool> visible = await store.PoolsAsync(actor, node.Name.ToUpperInvariant());
        Assert(visible.Items.Count == 1 && visible.Items[0].Id == pool.Id, "Selectors must intersect exact pool grants with case-insensitive node scope.");
        IpamStore limited = new(sql, access, protection, Options.Create(new IpamOptions { MaxInflightPerAccount = 1 }));
        IpamCreationIntent owned = await limited.ReserveCreationAsync(request with { Name = "operator-vm", Mac = "02:00:00:00:00:02" }, actor, "actor-scope");
        Assert(owned.Id != original.Id && owned.PlannedUuid != original.PlannedUuid, "Identical idempotency keys must be independently scoped to the original actor.");
        IpamPage<IpamBinding> firstPage = await store.BindingsAsync(pool.Id, admin, limit: 1);
        IpamPage<IpamBinding> lastPage = await store.BindingsAsync(pool.Id, admin, firstPage.NextCursor, limit: 1);
        Assert(firstPage.Items.Count == 1 && firstPage.NextCursor == firstPage.Items[0].Id && lastPage.Items.Count == 1 && lastPage.NextCursor is null && string.CompareOrdinal(firstPage.Items[0].Id, lastPage.Items[0].Id) < 0, "Binding pagination must filter and sort database rows before constructing response records.");
        Assert(firstPage.Items.Concat(lastPage.Items).Select(binding => binding.Id).ToHashSet().SetEquals([original.BindingId!, owned.BindingId!]), "Binding pages must retain both released history and the new reservation without duplication.");
        IpamPage<IpamBinding> scopedBindings = await store.BindingsAsync(pool.Id, actor);
        Assert(scopedBindings.Items.Count == 2 && scopedBindings.Items.All(binding => binding.NodeId == node.Id), "Binding queries must apply case-insensitive node scope before projecting response records.");
        await ExpectResourceAsync(() => store.GetIntentAsync(original.Id, actor), 403);
        await limited.QuarantineAsync(owned.Id);
        await ExpectResourceAsync(() => limited.ReserveCreationAsync(request with { Name = "operator-vm-2", IdempotencyKey = "quota-test", Mac = "02:00:00:00:00:03" }, actor, "quarantine-quota"), 409);
        await access.UpdateUserAsync(user.Id, new UpdateAdminUserInput(user.Revision, user.DisplayName, null, "operator", true, false, [node.Name]) { AllIpPools = false, IpPoolIds = [], AllImageVersions = false, ImageVersionIds = [] }, admin, "revoke-scopes");
        Assert((await store.PoolsAsync(actor)).Items.Count == 0, "An existing actor snapshot must not retain revoked pool scope.");
        await ExpectResourceAsync(() => limited.ReserveCreationAsync(request with { Name = "operator-vm", Mac = "02:00:00:00:00:02" }, actor, "revoked-reserve"), 403);
    }

    private static async Task VerifyAuditRollbackAsync(IpamStore store, ControlDatabase sql, string poolId, AdminActor admin)
    {
        IpamPool before = await store.PoolAsync(poolId, admin);
        await DatabaseFixture.RenameTableAsync(sql, "audit_events", "ipam_regression_hidden_audit");
        try
        {
            bool failed = false;
            try
            {
                await store.RegisterAddressesAsync(poolId, new IpamAddressRegistration(["192.0.2.11"], before.Revision), admin, "audit-failure");
            }
            catch (Exception exception) when (TestSql.ContainsDatabaseException(exception))
            {
                failed = true;
            }

            Assert(failed, "Missing transactional audit sink must fail address registration.");
        }
        finally
        {
            await DatabaseFixture.RenameTableAsync(sql, "ipam_regression_hidden_audit", "audit_events");
        }

        IpamPool after = await store.PoolAsync(poolId, admin);
        Assert(after.Revision == before.Revision && after.RegisteredAddresses == before.RegisteredAddresses, "Failed audit must roll back addresses and pool revision together.");
    }

    private static void ExpectInvalid(Action action)
    {
        try
        {
            action();
        }
        catch (ResourceException exception) when (exception.StatusCode == 400)
        {
            return;
        }

        throw new InvalidOperationException("Expected IPv4 validation rejection.");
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

        throw new InvalidOperationException($"Expected IPAM HTTP-equivalent status {status}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

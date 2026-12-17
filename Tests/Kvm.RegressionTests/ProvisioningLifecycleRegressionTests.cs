extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Persistence;
using ClusterApp::Cluster.Services;
using DiscUtils.Iso9660;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Xml.Linq;

public static class ProvisioningLifecycleRegressionTests
{
    private const string _agentId = "33333333-3333-4333-8333-333333333333";
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _fingerprint = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string _imageSha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    public static async Task RunProvisioningLifecycleRegressionTestsAsync()
    {
        await VerifyPureIdentityAndMarkersAsync();
        VerifyQemuDirectoryTraversalPermissions();
        VerifyCloudInitNetwork();
        VerifyCloudInitSeedEvidence();
        await DatabaseFixture.RunAsync("provisioning identity and receipts", VerifyDatabaseAsync);
    }

    private static void VerifyQemuDirectoryTraversalPermissions()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), $"kvm-qemu-directory-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Invoke(GetProvisionerMethod("SetDirectoryPermissions"), directory);
            UnixFileMode actual = File.GetUnixFileMode(directory);
            UnixFileMode expected = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute;
            Assert(actual == expected, "Private VM directories must grant only unprivileged QEMU search access without exposing names or writes.");
        }
        finally
        {
            Directory.Delete(directory);
        }

        Console.WriteLine("PASS provisioning: VM storage directories grant QEMU traversal without listing or write access");
    }

    private static async Task VerifyPureIdentityAndMarkersAsync()
    {
        ProvisioningIdentity identity = CreateIdentity("pure", _agentId) with
        {
            PlannedUuid = _uuid.ToUpperInvariant(),
            ExpectedAgentId = _agentId.ToUpperInvariant(),
            RequestFingerprint = _fingerprint.ToUpperInvariant(),
            ImageSha256 = _imageSha.ToUpperInvariant(),
        };
        identity = identity.Validate();
        Assert(
            identity.PlannedUuid == _uuid && identity.ExpectedAgentId == _agentId
            && identity.RequestFingerprint == _fingerprint && identity.ImageSha256 == _imageSha,
            "Validation must canonicalize UUIDs and hashes without changing safe business identifiers.");
        AssertThrows<ArgumentException>(() => (identity with { CreationId = "../escape" }).Validate(), "Unsafe creation IDs must fail.");
        AssertThrows<ArgumentException>(() => (identity with { IpBindingId = "binding\nsecret" }).Validate(), "Control characters must not enter markers or receipts.");
        AssertThrows<ArgumentException>(() => (identity with { PlannedUuid = Guid.Empty.ToString("D") }).Validate(), "The planned UUID must be nonempty.");
        AssertThrows<ArgumentException>(() => (identity with { ExpectedAgentId = "not-an-agent" }).Validate(), "The expected agent must be a canonical UUID.");
        AssertThrows<ArgumentException>(() => (identity with { RequestFingerprint = "short" }).Validate(), "Request fingerprints must be complete hashes.");
        AssertThrows<ArgumentException>(() => (identity with { RequestFingerprint = null! }).Validate(), "Null fingerprints must fail predictably.");
        AssertThrows<ArgumentException>(() => (identity with { ImageVersionId = string.Empty }).Validate(), "Identity-protected creation must identify an image version.");
        AssertThrows<ArgumentException>(() => (identity with { ImageSha256 = "invalid" }).Validate(), "Image digests must be complete hashes.");
        AssertThrows<ArgumentException>(() => (identity with { Attempt = 0 }).Validate(), "Creation attempt zero is reserved for termination tombstones.");
        (identity with { ImageVersionId = string.Empty, ImageSha256 = string.Empty, IpBindingId = string.Empty, Attempt = 0 }).Validate(requireImage: false);

        VirtualMachineProvisionRequest request = CreateRequest("marker-vm", identity);
        MethodInfo createXml = GetProvisionerMethod("CreateDomainXml");
        string xml = (string)Invoke(createXml, request, identity.PlannedUuid, "/fixture/code.fd", "/fixture/vars.fd", "/fixture/disk.qcow2", "/fixture/cloud-init.iso")!;
        XDocument document = XDocument.Parse(xml);
        XElement root = document.Root ?? throw new InvalidOperationException("Missing generated domain root.");
        Assert(root.Element("devices")?.Element("emulator") is null, "Generated domain XML must let libvirt select the host-specific QEMU executable.");
        string openVSwitchXml = (string)Invoke(
            GetProvisionerMethod("CreateDomainXmlForBridge"),
            request,
            identity.PlannedUuid,
            "/fixture/code.fd",
            "/fixture/vars.fd",
            "/fixture/disk.qcow2",
            "/fixture/cloud-init.iso",
            true)!;
        XElement openVSwitchPort = XDocument.Parse(openVSwitchXml).Root!.Element("devices")!.Element("interface")!.Element("virtualport")!;
        Assert(openVSwitchPort.Attribute("type")?.Value == "openvswitch", "Open vSwitch VM interfaces must include libvirt's Open vSwitch virtualport type.");
        XNamespace creationNamespace = "urn:kvmcontrol:creation";
        XElement creation = root.Element("metadata")!.Element(creationNamespace + "creation")!;
        Assert(
            root.Element("uuid")?.Value == identity.PlannedUuid && VirtualMachineOwnershipPolicy.GetOwnership(xml) == VirtualMachineOwnership.Full,
            "Planned UUID and the separate creation namespace must preserve existing managed ownership semantics.");
        Assert(
            creation.Attribute("id")?.Value == identity.CreationId && creation.Attribute("ipBindingId")?.Value == identity.IpBindingId,
            "The actual generated creation marker must bind the creation and IP binding.");
        ProvisioningReceipt receipt = new(
            identity.CreationId,
            identity.PlannedUuid,
            request.Name,
            identity.RequestFingerprint,
            identity.ExpectedAgentId,
            ProvisioningReceiptState.Created,
            false,
            identity.Attempt,
            ImageVersionId: identity.ImageVersionId,
            ImageSha256: identity.ImageSha256,
            IpBindingId: identity.IpBindingId);
        MethodInfo requireMarker = GetProvisionerMethod("RequireCreationMetadata");
        Invoke(requireMarker, xml, receipt);
        foreach (string attribute in new[] { "id", "uuid", "agentId", "fingerprint", "imageVersionId", "imageSha256", "ipBindingId", "attempt" })
        {
            XDocument changed = XDocument.Parse(xml);
            changed.Root!.Element("metadata")!.Element(creationNamespace + "creation")!.SetAttributeValue(attribute, "changed");
            AssertThrows<InvalidOperationException>(() => Invoke(requireMarker, changed.ToString(), receipt), $"A changed {attribute} marker must fail receipt verification.");
        }

        XDocument duplicate = XDocument.Parse(xml);
        duplicate.Root!.Element("metadata")!.Add(new XElement(creation));
        AssertThrows<InvalidOperationException>(() => Invoke(requireMarker, duplicate.ToString(), receipt), "Duplicate creation markers must fail.");
        XDocument missing = XDocument.Parse(xml);
        missing.Root!.Element("metadata")!.Element(creationNamespace + "creation")!.Remove();
        AssertThrows<InvalidOperationException>(() => Invoke(requireMarker, missing.ToString(), receipt), "Missing creation metadata must fail.");
        using LifecycleFixture fixture = new();
        await AssertThrowsAsync<InvalidOperationException>(() => fixture.Provisioner.CreateAsync(request, default), "The legacy create method cannot ignore a flagged identity.");
        Assert(fixture.Host.RawReads == 0 && fixture.Host.Mutations == 0, "Direct identity bypass must fail before any host calls.");
        Console.WriteLine("PASS provisioning pure: identity validation, planned UUID, independent managed/creation markers and bypass rejection");
    }

    private static void VerifyCloudInitNetwork()
    {
        VirtualMachineProvisionRequest request = CreateRequest("network-vm", CreateIdentity("network", _agentId)) with
        {
            CloudInit = new CloudInitConfiguration("fixture", ["ssh-ed25519 AAAA fixture"], "192.0.2.10/24", string.Empty, [], "one.example two.example"),
        };
        MethodInfo validate = GetProvisionerMethod("ValidateRequest");
        MethodInfo createNetwork = GetProvisionerMethod("CreateNetworkConfig");
        Invoke(validate, request);
        string network = ((string)Invoke(createNetwork, request)!).ReplaceLineEndings("\n");
        Assert(network.Contains("addresses: ['192.0.2.10/24']", StringComparison.Ordinal), "A static address without a gateway must be preserved.");
        Assert(!network.Contains("routes:", StringComparison.Ordinal), "A missing gateway must not produce an empty default route.");
        Assert(network.Contains("nameservers:\n      search: ['one.example', 'two.example']", StringComparison.Ordinal), "Search domains must remain separate YAML entries even without explicit DNS servers.");

        VirtualMachineProvisionRequest routed = request with
        {
            CloudInit = request.CloudInit with { Ipv4Gateway = "192.0.2.1", DnsServers = ["192.0.2.53"], SearchDomain = "single.example" },
        };
        Invoke(validate, routed);
        string routedNetwork = ((string)Invoke(createNetwork, routed)!).ReplaceLineEndings("\n");
        Assert(routedNetwork.Contains("routes:\n      - to: 0.0.0.0/0\n        via: 192.0.2.1", StringComparison.Ordinal), "The default route must use an explicit IPv4 CIDR for cloud-init's sysconfig renderer.");
        Assert(routedNetwork.Contains("addresses: [192.0.2.53]", StringComparison.Ordinal) && routedNetwork.Contains("search: ['single.example']", StringComparison.Ordinal), "Existing DNS servers and single search domains must be preserved.");

        VirtualMachineProvisionRequest dhcp = request with
        {
            CloudInit = request.CloudInit with { Ipv4Address = "dhcp", SearchDomain = string.Empty },
        };
        Invoke(validate, dhcp);
        string dhcpNetwork = (string)Invoke(createNetwork, dhcp)!;
        Assert(dhcpNetwork.Contains("dhcp4: true", StringComparison.Ordinal) && !dhcpNetwork.Contains("nameservers:", StringComparison.Ordinal), "DHCP without DNS overrides must retain its existing network configuration.");

        foreach (string invalid in new[] { "valid.example\nmalicious: true", "valid.example\n", "valid.example\tsecond.example", "bad'.example", "-invalid.example", "one two three four five six seven", new string('a', 64) + ".example" })
        {
            VirtualMachineProvisionRequest invalidRequest = request with { CloudInit = request.CloudInit with { SearchDomain = invalid } };
            AssertThrows<ArgumentException>(() => Invoke(validate, invalidRequest), "Malformed or excess DNS search domains must fail validation before host access.");
            AssertThrows<ArgumentException>(() => Invoke(createNetwork, invalidRequest), "Network generation must reject invalid domains rather than interpolate unsafe YAML.");
        }

        VirtualMachineProvisionRequest invalidGateway = request with { CloudInit = request.CloudInit with { Ipv4Gateway = "invalid" } };
        AssertThrows<ArgumentException>(() => Invoke(validate, invalidGateway), "Making the gateway optional must not permit a malformed supplied gateway.");
        Console.WriteLine("PASS provisioning network: optional gateway, multiple search domains, independent DNS overrides and malformed-input rejection");
    }

    private static void VerifyCloudInitSeedEvidence()
    {
        using LifecycleFixture fixture = new();
        ProvisioningIdentity identity = CreateIdentity("seed", _agentId);
        VirtualMachineProvisionRequest request = CreateRequest("seed-vm", identity);
        string directory = Path.Combine(fixture.StorageRoot, request.Name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ".creation-by-kvmcontrol"), $"{identity.CreationId}\n{identity.PlannedUuid}\n{identity.ExpectedAgentId}\n{identity.RequestFingerprint}\n");
        string seed = Path.Combine(directory, "cloud-init.iso");
        Invoke(GetProvisionerMethod("CreateCloudInitImage"), seed, request);
        using (FileStream stream = File.OpenRead(seed))
        using (CDReader filesystem = new(stream, true))
        {
            Assert(filesystem.VolumeLabel == "cidata", "The Joliet volume label must match NoCloud discovery exactly without malformed Unicode padding.");
            using Stream network = filesystem.OpenFile("network-config.;1", FileMode.Open);
            using StreamReader reader = new(network);
            string expected = (string)Invoke(GetProvisionerMethod("CreateNetworkConfig"), request)!;
            Assert(reader.ReadToEnd() == expected, "The attached seed must preserve the generated network configuration byte for byte.");
        }

        string xml = (string)Invoke(GetProvisionerMethod("CreateDomainXml"), request, identity.PlannedUuid, "/fixture/code.fd", "/fixture/vars.fd", "/fixture/disk.qcow2", seed)!;
        ProvisioningReceipt receipt = new(identity.CreationId, identity.PlannedUuid, request.Name, identity.RequestFingerprint, identity.ExpectedAgentId, ProvisioningReceiptState.Created, false, identity.Attempt, ImageVersionId: identity.ImageVersionId, ImageSha256: identity.ImageSha256, IpBindingId: identity.IpBindingId);
        MethodInfo read = typeof(VirtualMachineProvisioner).GetMethod("ReadCreationNetworkEvidence", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object? evidence = read.Invoke(fixture.Provisioner, [xml, receipt]);
        Assert(evidence is ValueTuple<string, string, string> actual && actual == (request.MacAddress, request.BridgeName, "dhcp"), "A generated seed must round-trip through actual creation network evidence verification.");
        XDocument altered = XDocument.Parse(xml);
        altered.Root!.Element("metadata")!.Element(XName.Get("creation", "urn:kvmcontrol:creation"))!.SetAttributeValue("networkSha256", new string('0', 64));
        try
        {
            read.Invoke(fixture.Provisioner, [altered.ToString(), receipt]);
            throw new InvalidOperationException("A network configuration digest mismatch must remain rejected.");
        }
        catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
        {
        }

        Console.WriteLine("PASS provisioning seed: exact NoCloud label, Joliet file readback and protected network evidence round-trip with tamper rejection");
    }

    private static async Task VerifyDatabaseAsync(DatabaseFixture fixture)
    {
        AgentIdentityStore agent = new(fixture.Cluster);
        AssertThrows<InvalidOperationException>(() => _ = agent.AgentId, "Uninitialized identity must never be invented on demand.");
        await agent.InitializeAsync();
        string agentId = agent.AgentId;
        Assert(Guid.TryParseExact(agentId, "D", out Guid parsed) && parsed != Guid.Empty && agentId.Length == 36, "The initialized agent ID must be a nonempty canonical durable GUID.");
        ClusterDatabaseClient otherDatabase = new(fixture.ConnectionString);
        AgentIdentityStore otherAgent = new(otherDatabase);
        await otherAgent.InitializeAsync();
        await agent.InitializeAsync();
        Assert(agent.AgentId == agentId && otherAgent.AgentId == agentId, "Independent stores and repeated initialization must retain one durable identity.");
        agent.RequireExpectedAgent(agentId);
        AssertThrows<InvalidOperationException>(() => agent.RequireExpectedAgent(Guid.NewGuid().ToString("D")), "An actual agent mismatch must fail.");
        ProvisioningReceiptStore receipts = new(fixture.Cluster);
        await receipts.InitializeAsync();
        await receipts.InitializeAsync();
        ProvisioningReceiptStore otherReceipts = new(otherDatabase);
        await otherReceipts.InitializeAsync();
        await VerifyDuplicateReceiptsAsync(receipts, otherReceipts, agentId);
        await VerifyStartupRecoveryAsync(receipts, otherReceipts, agentId);
        await VerifyTerminationFenceAsync(agent, receipts);
        await VerifyDeletionPreflightAsync(agent, receipts);
        await VerifyRetainedStorageDeletionAsync(agent, receipts);
        Console.WriteLine($"PASS provisioning MySQL: durable agent ID, duplicate/CAS safety, terminal fencing, UUID uniqueness, restart Unknown and read-only deletion preflight");
    }

    private static async Task VerifyDuplicateReceiptsAsync(ProvisioningReceiptStore receipts, ProvisioningReceiptStore other, string agentId)
    {
        ProvisioningIdentity identity = CreateIdentity("duplicate", agentId);
        (ProvisioningReceipt first, bool inserted) = await receipts.ReserveAsync("duplicate-vm", identity, ProvisioningReceiptState.Received, default);
        (ProvisioningReceipt repeated, bool insertedAgain) = await other.ReserveAsync("duplicate-vm", identity, ProvisioningReceiptState.Received, default);
        Assert(inserted && !insertedAgain && first == repeated, "The same ID and fingerprint must return the original durable receipt.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("duplicate-vm", identity with { RequestFingerprint = _imageSha }, ProvisioningReceiptState.Received, default), "A changed request fingerprint must conflict.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("duplicate-vm", identity with { Attempt = 2 }, ProvisioningReceiptState.Received, default), "A duplicate cannot change the execution attempt.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("duplicate-vm", identity with { ImageVersionId = "other-image" }, ProvisioningReceiptState.Received, default), "A duplicate cannot change image version.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("duplicate-vm", identity with { ImageSha256 = _fingerprint }, ProvisioningReceiptState.Received, default), "A duplicate cannot change image digest.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("duplicate-vm", identity with { IpBindingId = "other-binding" }, ProvisioningReceiptState.Received, default), "A duplicate cannot change its IP binding.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("renamed-vm", identity, ProvisioningReceiptState.Received, default), "A duplicate cannot change VM name.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.ReserveAsync("different-vm", identity with { CreationId = "uuid-conflict" }, ProvisioningReceiptState.Received, default), "A planned UUID cannot be reused by another creation ID.");
        Assert(await receipts.GetAsync("uuid-conflict", default) is null, "A conflicting UUID reservation must not leave a second receipt.");
        Assert(await other.HasTrackedNameAsync("duplicate-vm", default), "Name-only deletion guards must observe durable tracked names across store instances.");
        ProvisioningReceipt executing = await receipts.TransitionAsync(first, ProvisioningReceiptState.Executing, false, null, null, default);
        await AssertThrowsAsync<InvalidOperationException>(() => other.TransitionAsync(first, ProvisioningReceiptState.Executing, false, null, null, default), "Only one receipt CAS can claim execution.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.TransitionAsync(executing, ProvisioningReceiptState.Executing, false, null, null, default), "Executing cannot transition back into another execution.");
        await AssertThrowsAsync<InvalidOperationException>(() => other.TransitionAsync(executing, ProvisioningReceiptState.Created, true, null, null, default), "Created can never assert release evidence.");
        ProvisioningReceipt created = await receipts.TransitionAsync(executing, ProvisioningReceiptState.Created, false, null, null, default);
        Assert(
            created.ImageVersionId == identity.ImageVersionId && created.ImageSha256 == identity.ImageSha256 && created.IpBindingId == identity.IpBindingId,
            "Safe immutable image and binding identities must survive receipt transitions.");
    }

    private static async Task VerifyStartupRecoveryAsync(ProvisioningReceiptStore receipts, ProvisioningReceiptStore restarted, string agentId)
    {
        ProvisioningIdentity creatingIdentity = CreateIdentity("restart-create", agentId);
        (ProvisioningReceipt creating, _) = await receipts.ReserveAsync("restart-create-vm", creatingIdentity, ProvisioningReceiptState.Received, default);
        creating = await receipts.TransitionAsync(creating, ProvisioningReceiptState.Executing, false, null, null, default);
        ProvisioningIdentity deletingIdentity = CreateIdentity("restart-delete", agentId);
        (ProvisioningReceipt deleting, _) = await receipts.ReserveAsync("restart-delete-vm", deletingIdentity, ProvisioningReceiptState.Received, default);
        deleting = await receipts.TransitionAsync(deleting, ProvisioningReceiptState.Executing, false, null, null, default);
        deleting = await receipts.TransitionAsync(deleting, ProvisioningReceiptState.Created, false, null, null, default);
        deleting = await receipts.TransitionAsync(deleting, ProvisioningReceiptState.Deleting, false, null, "restart-delete-id", default);
        ProvisioningIdentity receivedIdentity = CreateIdentity("restart-received", agentId);
        await receipts.ReserveAsync("restart-received-vm", receivedIdentity, ProvisioningReceiptState.Received, default);
        await restarted.InitializeAsync();
        ProvisioningReceipt recoveredCreating = await restarted.GetAsync(creating.CreationId, default) ?? throw new InvalidOperationException("Missing recovered create.");
        ProvisioningReceipt recoveredDeleting = await restarted.GetAsync(deleting.CreationId, default) ?? throw new InvalidOperationException("Missing recovered delete.");
        Assert(
            recoveredCreating is { State: ProvisioningReceiptState.Unknown, CanRelease: false, Error: "AgentRestarted" }
            && recoveredCreating.Revision == creating.Revision + 1,
            "An interrupted creation must become Unknown without release evidence.");
        Assert(
            recoveredDeleting is { State: ProvisioningReceiptState.Unknown, CanRelease: false, Error: "AgentRestarted", DeleteId: "restart-delete-id" }
            && recoveredDeleting.Revision == deleting.Revision + 1,
            "An interrupted deletion must become Unknown and retain its attempt ID.");
        Assert((await restarted.GetAsync(receivedIdentity.CreationId, default))?.State == ProvisioningReceiptState.Received, "Received records remain durable without startup replay.");
        await AssertThrowsAsync<InvalidOperationException>(() => receipts.TransitionAsync(creating, ProvisioningReceiptState.Created, false, null, null, default), "A pre-restart owner cannot publish a stale successful result.");
        await restarted.InitializeAsync();
        Assert((await restarted.GetAsync(creating.CreationId, default))?.Revision == recoveredCreating.Revision, "Repeated initialization must not keep modifying Unknown evidence.");
    }

    private static async Task VerifyTerminationFenceAsync(AgentIdentityStore agent, ProvisioningReceiptStore receipts)
    {
        using LifecycleFixture fixture = new(receipts);
        ProvisioningLifecycleService lifecycle = new(agent, receipts, fixture.Provisioner, fixture.Host, fixture.Locks, NullLogger<ProvisioningLifecycleService>.Instance);
        ProvisioningIdentity identity = CreateIdentity("late-create", agent.AgentId);
        await AssertThrowsAsync<KeyNotFoundException>(() => lifecycle.GetReceiptAsync(identity.CreationId, agent.AgentId, default), "A missing receipt is not release evidence.");
        ProvisioningReceipt terminated = await lifecycle.TerminateAsync(identity.CreationId, agent.AgentId, "late-vm", identity.PlannedUuid, identity.RequestFingerprint, default);
        Assert(terminated is { State: ProvisioningReceiptState.Terminated, CanRelease: true, Attempt: 0 }, "Termination before receipt creation must durably fence the late request and prove raw absence.");
        int rawReads = fixture.Host.RawReads;
        await AssertThrowsAsync<InvalidOperationException>(() => lifecycle.CreateAsync(CreateRequest("late-vm", identity), identity, default), "A delayed valid create must not revive a termination tombstone.");
        Assert(fixture.Host.RawReads == rawReads && fixture.Host.Mutations == 0, "The fenced create must fail without querying or mutating the host.");
        Assert((await lifecycle.GetReceiptAsync(identity.CreationId, agent.AgentId, default)) == terminated, "A rejected late request must preserve the terminal receipt.");
        await AssertThrowsAsync<InvalidOperationException>(() => fixture.Provisioner.DeleteAsync("late-vm", false, true, default), "Name-only deletion must not bypass a tracked creation tombstone.");
        await AssertThrowsAsync<InvalidOperationException>(() => fixture.Provisioner.DeleteIfUuidMatchesAsync("late-vm", identity.PlannedUuid, false, true, default), "The untracked expected-UUID API must not bypass a tracked creation receipt.");
        Assert(fixture.Host.Mutations == 0, "Rejected legacy deletion paths must perform no host mutation.");
        await AssertThrowsAsync<InvalidOperationException>(() => receipts.TransitionAsync(terminated, ProvisioningReceiptState.Executing, false, null, null, default), "Terminal tombstones cannot transition back to Executing.");
        await AssertThrowsAsync<InvalidOperationException>(() => lifecycle.TerminateAsync(identity.CreationId, agent.AgentId, "late-vm", identity.PlannedUuid, _imageSha, default), "Termination must reject a changed fingerprint.");
        await AssertThrowsAsync<InvalidOperationException>(() => lifecycle.GetReceiptAsync(identity.CreationId, Guid.NewGuid().ToString("D"), default), "Receipt reads must reject an actual agent mismatch.");

        ProvisioningIdentity residueIdentity = CreateIdentity("unmanaged-residue", agent.AgentId);
        fixture.Host.Existing = new VirshVirtualMachine("residue-vm", residueIdentity.PlannedUuid, 0, VirshVirtualMachineState.Shutoff, 1024, 1, true);
        ProvisioningReceipt unknown = await lifecycle.TerminateAsync(residueIdentity.CreationId, agent.AgentId, "residue-vm", residueIdentity.PlannedUuid, residueIdentity.RequestFingerprint, default);
        Assert(
            unknown is { State: ProvisioningReceiptState.Unknown, CanRelease: false } && fixture.Host.FilteredReads == 0 && fixture.Host.Mutations == 0,
            "Unmanaged raw domain residue must remain Unknown even though filtered VM lookup would return null; termination must never delete it.");
        fixture.Host.Existing = null;
        ProvisioningIdentity storedIdentity = CreateIdentity("retained-storage", agent.AgentId);
        Directory.CreateDirectory(Path.Combine(fixture.StorageRoot, "stored-vm"));
        File.WriteAllText(Path.Combine(fixture.StorageRoot, "stored-vm", "cloud-init.iso"), "retained-static-network-seed");
        ProvisioningReceipt retained = await lifecycle.TerminateAsync(storedIdentity.CreationId, agent.AgentId, "stored-vm", storedIdentity.PlannedUuid, storedIdentity.RequestFingerprint, default);
        Assert(retained is { State: ProvisioningReceiptState.Unknown, CanRelease: false }, "Retained Cloud-init storage must block release even when both raw domain APIs prove absence.");
    }

    private static async Task VerifyDeletionPreflightAsync(AgentIdentityStore agent, ProvisioningReceiptStore receipts)
    {
        foreach (bool correctedForce in new[] { false, true })
        {
            string suffix = correctedForce ? "force" : "shutoff";
            string name = "delete-policy-" + suffix;
            ProvisioningIdentity identity = CreateIdentity(name, agent.AgentId);
            (ProvisioningReceipt receipt, _) = await receipts.ReserveAsync(name, identity, ProvisioningReceiptState.Received, default);
            receipt = await receipts.TransitionAsync(receipt, ProvisioningReceiptState.Executing, false, null, null, default);
            receipt = await receipts.TransitionAsync(receipt, ProvisioningReceiptState.Created, false, null, null, default);
            using LifecycleFixture fixture = new(receipts);
            fixture.Host.Existing = new VirshVirtualMachine(name, identity.PlannedUuid, 1, VirshVirtualMachineState.Running, 1024, 1, true);
            fixture.Host.DefinitionXml = (string)Invoke(
                GetProvisionerMethod("CreateDomainXml"),
                CreateRequest(name, identity),
                identity.PlannedUuid,
                "/fixture/code.fd",
                "/fixture/vars.fd",
                "/fixture/disk.qcow2",
                "/fixture/cloud-init.iso")!;
            ProvisioningLifecycleService lifecycle = new(agent, receipts, fixture.Provisioner, fixture.Host, fixture.Locks, NullLogger<ProvisioningLifecycleService>.Instance);
            string refusedDeleteId = "refused-" + suffix;
            await AssertThrowsAsync<InvalidOperationException>(
                () => lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, refusedDeleteId, false, false, default),
                "A running tracked VM without force must fail before claiming a durable deletion attempt.");
            Assert(
                await receipts.GetAsync(identity.CreationId, default) == receipt && fixture.Host.Mutations == 0,
                "Read-only deletion refusal must preserve receipt state, revision, error and DeleteId exactly and perform no mutation.");

            string originalXml = fixture.Host.DefinitionXml;
            XDocument changed = XDocument.Parse(originalXml);
            changed.Root!.Element("metadata")!.Element(XName.Get("creation", "urn:kvmcontrol:creation"))!.SetAttributeValue("fingerprint", _imageSha);
            fixture.Host.DefinitionXml = changed.ToString();
            await AssertThrowsAsync<InvalidOperationException>(
                () => lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, "stale-marker-" + suffix, true, false, default),
                "A changed creation marker must fail in read-only preflight.");
            Assert(
                await receipts.GetAsync(identity.CreationId, default) == receipt && fixture.Host.Mutations == 0,
                "Marker mismatch must not reserve a deletion ID or mutate its receipt.");
            fixture.Host.DefinitionXml = originalXml;
            if (!correctedForce)
            {
                fixture.Host.Existing = fixture.Host.Existing with { Id = 0, State = VirshVirtualMachineState.Shutoff };
            }

            string correctedDeleteId = "corrected-" + suffix;
            ProvisioningReceipt? claimedAtMutation = null;
            fixture.Host.BeforeMutationAsync = async () =>
            {
                claimedAtMutation = await receipts.GetAsync(identity.CreationId, default);
            };
            await AssertThrowsAsync<InvalidOperationException>(
                () => lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, correctedDeleteId, correctedForce, false, default),
                "The corrected request must reach the fake host mutation guard rather than an old-ID conflict.");
            Assert(
                claimedAtMutation is { State: ProvisioningReceiptState.Deleting, CanRelease: false }
                    && claimedAtMutation.DeleteId == correctedDeleteId && claimedAtMutation.Revision == receipt.Revision + 1
                    && fixture.Host.Mutations == 1,
                "Shutting off the VM or explicitly forcing must permit exactly one new CAS before the fake mutation boundary.");
            ProvisioningReceipt ambiguous = await receipts.GetAsync(identity.CreationId, default)
                ?? throw new InvalidOperationException("Missing ambiguous deletion receipt.");
            Assert(
                ambiguous is { State: ProvisioningReceiptState.Unknown, CanRelease: false } && ambiguous.DeleteId == correctedDeleteId,
                "Once the mutation boundary is reached, a failure must retain Unknown and its durable deletion identity.");
            ProvisioningReceipt duplicate = await lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, correctedDeleteId, correctedForce, false, default);
            Assert(duplicate == ambiguous && fixture.Host.Mutations == 1, "Retrying an ambiguous delete with the same ID must not replay its host mutation.");
            await AssertThrowsAsync<InvalidOperationException>(
                () => lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, "third-" + suffix, true, false, default),
                "A different ID cannot reset an ambiguous deletion attempt.");
            Assert(
                await receipts.GetAsync(identity.CreationId, default) == ambiguous && fixture.Host.Mutations == 1,
                "Ambiguous mutation evidence must remain unchanged after rejected correction attempts.");
        }
    }

    private static async Task VerifyRetainedStorageDeletionAsync(AgentIdentityStore agent, ProvisioningReceiptStore receipts)
    {
        string name = "delete-retained-seed";
        ProvisioningIdentity identity = CreateIdentity(name, agent.AgentId);
        (ProvisioningReceipt receipt, _) = await receipts.ReserveAsync(name, identity, ProvisioningReceiptState.Received, default);
        receipt = await receipts.TransitionAsync(receipt, ProvisioningReceiptState.Executing, false, null, null, default);
        receipt = await receipts.TransitionAsync(receipt, ProvisioningReceiptState.Created, false, null, null, default);
        using LifecycleFixture fixture = new(receipts);
        fixture.Host.Existing = new VirshVirtualMachine(name, identity.PlannedUuid, 0, VirshVirtualMachineState.Shutoff, 1024, 1, true);
        fixture.Host.DefinitionXml = (string)Invoke(
            GetProvisionerMethod("CreateDomainXml"),
            CreateRequest(name, identity),
            identity.PlannedUuid,
            "/fixture/code.fd",
            "/fixture/vars.fd",
            "/fixture/disk.qcow2",
            "/fixture/cloud-init.iso")!;
        fixture.Host.AllowSuccessfulUndefine = true;
        string directory = Path.Combine(fixture.StorageRoot, name);
        Directory.CreateDirectory(directory);
        string seedPath = Path.Combine(directory, "cloud-init.iso");
        File.WriteAllText(seedPath, "retained-static-network-seed");
        ProvisioningReceipt? claimedAtMutation = null;
        fixture.Host.BeforeMutationAsync = async () =>
        {
            claimedAtMutation = await receipts.GetAsync(identity.CreationId, default);
        };
        ProvisioningLifecycleService lifecycle = new(agent, receipts, fixture.Provisioner, fixture.Host, fixture.Locks, NullLogger<ProvisioningLifecycleService>.Instance);
        ProvisioningReceipt deleted = await lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, "retain-seed-delete", false, false, default);
        Assert(
            claimedAtMutation is { State: ProvisioningReceiptState.Deleting, DeleteId: "retain-seed-delete" }
                && deleted is { State: ProvisioningReceiptState.Deleted, CanRelease: false, Error: "StorageRetained", DeleteId: "retain-seed-delete" }
                && fixture.Host.Existing is null && fixture.Host.Mutations == 1 && File.Exists(seedPath),
            "A confirmed domain deletion with intentionally retained seed is Deleted but cannot release its IP binding.");
        Assert(await receipts.GetAsync(identity.CreationId, default) == deleted, "The durable receipt must preserve the domain/storage result distinction.");
        ProvisioningReceipt repeated = await lifecycle.DeleteAsync(name, identity.PlannedUuid, identity.CreationId, agent.AgentId, "retain-seed-delete", false, false, default);
        Assert(repeated == deleted && fixture.Host.Mutations == 1, "Successful deletion with retained storage must not replay or clean the seed on retry.");
    }

    private static ProvisioningIdentity CreateIdentity(string id, string agentId)
    {
        return new ProvisioningIdentity(id, Guid.NewGuid().ToString("D"), agentId, _fingerprint, "image-v1", _imageSha, "binding-" + id).Validate();
    }

    private static VirtualMachineProvisionRequest CreateRequest(string name, ProvisioningIdentity identity)
    {
        CloudInitConfiguration cloudInit = new("fixture", ["ssh-ed25519 AAAA fixture"], "dhcp", string.Empty, [], string.Empty);
        return new VirtualMachineProvisionRequest(name, 1024, 1, "image.qcow2", "br-fixture", "02:00:00:00:00:01", cloudInit, false, identity);
    }

    private static MethodInfo GetProvisionerMethod(string name)
    {
        return typeof(VirtualMachineProvisioner).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Missing provisioning method {name}.");
    }

    private static object? Invoke(MethodInfo method, params object?[] parameters)
    {
        try
        {
            return method.Invoke(null, parameters);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw new System.Diagnostics.UnreachableException();
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static async Task AssertThrowsAsync<TException>(Func<Task> action, string message)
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

        throw new InvalidOperationException(message);
    }

    private sealed class LifecycleFixture : IDisposable
    {
        public LifecycleFixture(ProvisioningReceiptStore? receipts = null)
        {
            StorageRoot = Path.Combine(Path.GetTempPath(), "kvm-receipt-regression-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(StorageRoot);
            Provisioner = new VirtualMachineProvisioner(
                Options.Create(new ProvisioningOptions { VirtualMachineDirectory = StorageRoot }),
                Host,
                Locks,
                NullLogger<VirtualMachineProvisioner>.Instance,
                provisioningReceiptStore: receipts);
        }

        public string StorageRoot { get; }

        public EvidenceHost Host { get; } = new();

        public VirtualMachineLockManager Locks { get; } = new();

        public VirtualMachineProvisioner Provisioner { get; }

        public void Dispose()
        {
            Directory.Delete(StorageRoot, true);
        }
    }

    private sealed class EvidenceHost : IVirshClient
    {
        public VirshVirtualMachine? Existing { get; set; }

        public string? DefinitionXml { get; set; }

        public Func<Task>? BeforeMutationAsync { get; set; }

        public bool AllowSuccessfulUndefine { get; set; }

        public int RawReads { get; private set; }

        public int FilteredReads { get; private set; }

        public int Mutations { get; private set; }

        public Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken)
        {
            RawReads++;
            return Task.FromResult(Matches(name));
        }

        public Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken)
        {
            RawReads++;
            return Task.FromResult(Matches(name) ? Existing : null);
        }

        public Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken)
        {
            FilteredReads++;
            return Task.FromResult(Matches(name) && DefinitionXml is not null ? Existing : null);
        }

        public Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<VirshVirtualMachine>>([]);
        }

        public Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Matches(name) && DefinitionXml is not null
                ? VirtualMachineOwnershipPolicy.GetOwnership(DefinitionXml)
                : VirtualMachineOwnership.None);
        }

        public Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult(Matches(name) && DefinitionXml is not null
                && VirtualMachineOwnershipPolicy.GetOwnership(DefinitionXml) != VirtualMachineOwnership.None);
        }

        public Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<string> GetDomainStatsAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken)
        {
            if (!Matches(name) || DefinitionXml is null)
            {
                throw new NotSupportedException();
            }

            return Task.FromResult(new VirshDomainXml(DefinitionXml, VirshDomainXmlParser.Parse(DefinitionXml)));
        }

        public Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task UndefineAsync(string name, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public async Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
        {
            if (BeforeMutationAsync is not null)
            {
                await BeforeMutationAsync();
            }

            if (AllowSuccessfulUndefine && Matches(name) && Existing?.Uuid == uuid)
            {
                Mutations++;
                Existing = null;
                return true;
            }

            throw UnexpectedMutation();
        }

        public async Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken)
        {
            if (BeforeMutationAsync is not null)
            {
                await BeforeMutationAsync();
            }

            throw UnexpectedMutation();
        }

        public Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        public Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken)
        {
            throw UnexpectedMutation();
        }

        private bool Matches(string name)
        {
            return Existing is not null && (Existing.Name == name || Existing.Uuid == name);
        }

        private InvalidOperationException UnexpectedMutation()
        {
            Mutations++;
            return new InvalidOperationException("The provisioning receipt fixture forbids all host mutations.");
        }
    }
}

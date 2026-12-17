extern alias ClusterApp;

using ClusterApp::Cluster.Interface;
using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Xml.Linq;

namespace Kvm.RegressionTests;

public static class AdoptionRegressionTests
{
    private const string _uuid = "11111111-1111-4111-8111-111111111111";
    private const string _foreignUuid = "22222222-2222-4222-8222-222222222222";
    private const string _baseXml = "<domain type=\"kvm\"><name>existing</name><uuid>11111111-1111-4111-8111-111111111111</uuid><metadata><foreign xmlns=\"urn:foreign\">keep</foreign></metadata><memory unit=\"KiB\">8388608</memory><currentMemory unit=\"KiB\">8388608</currentMemory><vcpu>4</vcpu><devices><disk type=\"file\" device=\"disk\"><driver type=\"qcow2\"/><source file=\"/external/disk.qcow2\"/><target dev=\"vda\"/></disk></devices></domain>";

    public static async Task RunAdoptionRegressionTestsAsync()
    {
        await VerifyOwnershipAndFingerprintAsync();
        await VerifyFakeCommandAdoptionAsync();
        await VerifyConfigurationOnlyBoundariesAsync();
        Console.WriteLine("PASS adoption Cluster: ownership modes, metadata-only fake virsh execution, stale UUID/fingerprint checks, configuration-only boundaries and default-off policy");
    }

    private static async Task VerifyOwnershipAndFingerprintAsync()
    {
        string marker = VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(_uuid);
        string adopted = WithMetadata(_baseXml, marker);
        string fullOwnership = WithMetadata(_baseXml, marker.Replace(" mode=\"configuration-only\"", string.Empty, StringComparison.Ordinal));
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(_baseXml) == VirtualMachineOwnership.None, "Unmarked domains are not managed.");
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(fullOwnership) == VirtualMachineOwnership.Full, "A recognized marker without a mode grants full ownership.");
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(adopted) == VirtualMachineOwnership.ConfigurationOnly, "A configuration-only marker matches the domain UUID.");
        Assert(VirtualMachineOwnershipPolicy.Resolve(adopted, _baseXml) == VirtualMachineOwnership.ConfigurationOnly, "Persistent configuration-only ownership works when the running XML is unmarked.");
        Assert(VirtualMachineOwnershipPolicy.Resolve(adopted, fullOwnership) == VirtualMachineOwnership.None, "Conflicting persistent and live ownership fails closed.");
        Assert(VirtualMachineOwnershipPolicy.Resolve(fullOwnership, adopted) == VirtualMachineOwnership.None, "A live configuration-only marker conflicts with persistent full ownership.");
        Assert(VirtualMachineOwnershipPolicy.Fingerprint(_baseXml) == VirtualMachineOwnershipPolicy.Fingerprint(adopted), "Adoption metadata must not change the canonical guest-configuration fingerprint.");

        string noMetadata = _baseXml.Replace("<metadata><foreign xmlns=\"urn:foreign\">keep</foreign></metadata>", string.Empty, StringComparison.Ordinal);
        string emptyMetadata = noMetadata.Replace("<memory", "<metadata/><memory", StringComparison.Ordinal);
        Assert(VirtualMachineOwnershipPolicy.Fingerprint(noMetadata) == VirtualMachineOwnershipPolicy.Fingerprint(WithMetadata(noMetadata, marker)), "Adoption of a guest without metadata preserves its fingerprint.");
        Assert(VirtualMachineOwnershipPolicy.Fingerprint(emptyMetadata) == VirtualMachineOwnershipPolicy.Fingerprint(WithMetadata(emptyMetadata, marker)), "Originally empty metadata is normalized consistently before and after adoption.");
        string whitespaceMetadata = noMetadata.Replace("<memory", "<metadata> \n </metadata><memory", StringComparison.Ordinal);
        Assert(VirtualMachineOwnershipPolicy.Fingerprint(whitespaceMetadata) == VirtualMachineOwnershipPolicy.Fingerprint(WithMetadata(whitespaceMetadata, marker)), "Whitespace-only metadata is normalized consistently before and after adoption.");

        string wrongMarker = marker.Replace(_uuid, _foreignUuid, StringComparison.Ordinal);
        string wrongUuid = WithMetadata(_baseXml, wrongMarker);
        Assert(VirshDomainXmlParser.Parse(wrongUuid).Uuid == _uuid, "The UUID mismatch fixture changes only the marker, never the domain identity.");
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(wrongUuid) == VirtualMachineOwnership.None, "A marker UUID mismatch fails closed.");
        string unsupported = WithMetadata(_baseXml, marker.Replace("version=\"1\"", "version=\"7\"", StringComparison.Ordinal));
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(unsupported) == VirtualMachineOwnership.None, "Unknown marker versions fail closed.");
        string emptyIdentity = "<domain><name>existing</name><uuid>00000000-0000-0000-0000-000000000000</uuid><metadata><managed xmlns=\"urn:kvmcontrol:managed\" version=\"1\" mode=\"configuration-only\">00000000-0000-0000-0000-000000000000</managed></metadata></domain>";
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(emptyIdentity) == VirtualMachineOwnership.None, "An empty UUID never grants ownership, even when marker and domain UUID match.");
        await ExpectArgumentExceptionAsync(() => Task.Run(() => VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(Guid.Empty.ToString())));
        Assert(VirtualMachineOwnershipPolicy.Fingerprint(WithMetadata(_baseXml, "<foreign xmlns=\"urn:other\">changed</foreign>")) != VirtualMachineOwnershipPolicy.Fingerprint(_baseXml), "Foreign metadata remains part of the stale-preview fingerprint.");
    }

    private static async Task VerifyFakeCommandAdoptionAsync()
    {
        FakeVirshHost host = new();
        IVirshClient client = host.CreateClient();
        VirtualMachineLockManager locks = new();
        VirtualMachineAdoptionService disabled = new(Options.Create(new ProvisioningOptions()), client, locks);
        Assert(!(await disabled.ListCandidatesAsync(CancellationToken.None)).Any() && !disabled.Enabled, "Adoption is disabled by default and lists no candidates.");
        await ExpectInvalidOperationAsync(() => disabled.GetPreviewAsync("existing", CancellationToken.None));
        await ExpectInvalidOperationAsync(() => disabled.AdoptAsync("existing", _uuid, new string('a', 64), CancellationToken.None));
        Assert(host.Commands.Count == 0, "Disabled adoption never invokes virsh.");

        VirtualMachineAdoptionService service = new(
            Options.Create(new ProvisioningOptions { AllowExistingVirtualMachineAdoption = true }),
            client,
            locks);
        VirtualMachineAdoptionCandidate[] candidates = (await service.ListCandidatesAsync(CancellationToken.None)).ToArray();
        Assert(candidates.Length == 1 && candidates[0].Eligible && candidates[0].VirtualMachine.Name == "existing", "A persistent unowned guest is eligible for explicit adoption.");
        VirtualMachineAdoptionPreview preview = await service.GetPreviewAsync("existing", CancellationToken.None);
        Assert(preview.PersistentVirtualCpuCount == 4 && preview.PersistentMemoryMiB == 8192, "Preview resources come from persistent XML.");
        await ExpectInvalidOperationAsync(() => service.AdoptAsync("existing", _foreignUuid, preview.ConfigurationFingerprint, CancellationToken.None));
        string staleFingerprint = (preview.ConfigurationFingerprint[0] == 'a' ? "b" : "a") + preview.ConfigurationFingerprint[1..];
        await ExpectInvalidOperationAsync(() => service.AdoptAsync("existing", _uuid, staleFingerprint, CancellationToken.None));
        await ExpectArgumentExceptionAsync(() => service.AdoptAsync("existing", Guid.Empty.ToString(), preview.ConfigurationFingerprint, CancellationToken.None));
        Assert(host.MarkerCalls == 0, "UUID and fingerprint mismatches fail before metadata mutation.");

        VirshVirtualMachine adopted = await service.AdoptAsync("existing", _uuid, preview.ConfigurationFingerprint.ToUpperInvariant(), CancellationToken.None);
        Assert(adopted.ConfigOnly && host.MarkerCalls == 1, "A matching uppercase SHA-256 preview is normalized and grants configuration-only access.");
        string[][] markerCommands = host.Commands.Where(command => command[0] == "metadata").ToArray();
        string[] expectedMetadataCommand = ["metadata", _uuid, "--uri", VirtualMachineOwnershipPolicy.Namespace, "--key", "kvmcontrol", "--set", VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(_uuid), "--config"];
        Assert(markerCommands.Length == 1 && markerCommands[0].SequenceEqual(expectedMetadataCommand), "Adoption performs exactly the expected persistent virsh metadata update.");
        Assert(host.Commands.All(command => command[0] is "list" or "dominfo" or "dumpxml" or "metadata"), "Adoption never invokes define, undefine, power or storage commands.");
        Assert(host.PersistentXml.Contains("<foreign xmlns=\"urn:foreign\">keep</foreign>", StringComparison.Ordinal), "The existing foreign metadata is preserved.");
        Assert(VirtualMachineOwnershipPolicy.GetOwnership(host.PersistentXml) == VirtualMachineOwnership.ConfigurationOnly, "The marker was applied to persistent XML.");
        Assert(!VirtualMachineOwnershipPolicy.HasMarker(host.LiveXml), "Persistent adoption does not mutate the running guest XML.");
        bool inspectedInactive = host.Commands.Any(command => command[0] == "dumpxml" && command.Contains("--inactive", StringComparer.Ordinal));
        bool inspectedLive = host.Commands.Any(command => command[0] == "dumpxml" && !command.Contains("--inactive", StringComparer.Ordinal));
        Assert(inspectedInactive && inspectedLive, "Running ownership checks inspect distinct inactive and live XML.");
        Assert(await client.GetOwnershipAsync("existing", CancellationToken.None) == VirtualMachineOwnership.ConfigurationOnly, "The real virsh client recognizes inactive ownership when live XML has no marker.");

        VirshVirtualMachine[] managed = (await client.ListVirtualMachinesAsync(CancellationToken.None)).ToArray();
        Assert(managed.Length == 1 && managed[0].ConfigOnly, "The adopted guest reappears as configuration-only in managed inventory.");
        VirtualMachineAdoptionCandidate[] relisted = (await service.ListCandidatesAsync(CancellationToken.None)).ToArray();
        Assert(relisted.Length == 1 && relisted[0].Eligible && relisted[0].VirtualMachine.ConfigOnly, "A configuration-only guest remains eligible for a full-adoption upgrade.");
        VirshVirtualMachine retry = await service.AdoptAsync("existing", _uuid, preview.ConfigurationFingerprint, CancellationToken.None);
        Assert(retry.ConfigOnly && host.MarkerCalls == 1, "Retrying the original preview does not write another marker.");

        string fullMarker = VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(_uuid).Replace(" mode=\"configuration-only\"", string.Empty, StringComparison.Ordinal);
        host.LiveXml = WithMetadata(_baseXml, fullMarker);
        Assert(await client.GetOwnershipAsync("existing", CancellationToken.None) == VirtualMachineOwnership.None, "The real virsh client fails closed on a conflicting live marker.");
        Assert(await client.GetVirtualMachineAsync("existing", CancellationToken.None) is null, "A conflicting running guest is not returned as managed.");
        host.PersistentXml = WithMetadata(_baseXml, fullMarker);
        host.LiveXml = _baseXml;
        Assert(await client.GetOwnershipAsync("existing", CancellationToken.None) == VirtualMachineOwnership.Full, "The real virsh client preserves full ownership for the original marker format.");
    }

    private static async Task VerifyConfigurationOnlyBoundariesAsync()
    {
        FakeVirshHost host = new()
        {
            PersistentXml = WithMetadata(_baseXml, VirtualMachineOwnershipPolicy.CreateConfigurationOnlyMarker(_uuid)),
        };
        IVirshClient client = host.CreateClient();
        VirtualMachineLockManager locks = new();
        VirtualMachineProvisioner provisioner = new(
            Options.Create(new ProvisioningOptions()),
            client,
            locks,
            NullLogger<VirtualMachineProvisioner>.Instance);

        await ExpectConfigurationOnlyRejectionAsync(() => provisioner.DeleteAsync("existing", true, false, CancellationToken.None));
        await ExpectConfigurationOnlyRejectionAsync(() => provisioner.DeleteAsync("existing", true, true, CancellationToken.None));
        Assert(host.Commands.All(command => command[0] is "dominfo" or "dumpxml"), "Forced deletion, with or without storage removal, rejects before force-off, undefine or any host mutation.");

        VirtualMachineConfigurationManager manager = new(
            Options.Create(new ProvisioningOptions()),
            client,
            locks,
            NullLogger<VirtualMachineConfigurationManager>.Instance);
        VirshVirtualMachineConfig configuration = await manager.GetConfigAsync("existing", CancellationToken.None);
        Assert(configuration.ConfigOnly && configuration.SystemDisk is null, "Configuration-only reads expose CPU and memory without claiming an external system disk.");
        await ExpectConfigurationOnlyRejectionAsync(() => manager.ResizeSystemDiskAsync("existing", 100, CancellationToken.None));
        Assert(host.Commands.All(command => command[0] is "dominfo" or "dumpxml") && host.MarkerCalls == 0, "Disk resize rejects before qemu-img, blockresize or any host mutation.");
    }

    private static string WithMetadata(string xml, string marker)
    {
        XElement root = XElement.Parse(xml);
        XElement? metadata = root.Element("metadata");
        if (metadata is null)
        {
            metadata = new XElement("metadata");
            root.Add(metadata);
        }

        metadata.Add(XElement.Parse(marker));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static async Task ExpectArgumentExceptionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException("Expected invalid adoption input to be rejected.");
    }

    private static async Task ExpectInvalidOperationAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("Expected an adoption precondition failure.");
    }

    private static async Task ExpectConfigurationOnlyRejectionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("Configuration-only", StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException("Expected configuration-only ownership to be rejected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FakeVirshHost
    {
        public string PersistentXml { get; set; } = _baseXml;

        public string LiveXml { get; set; } = _baseXml;

        public int MarkerCalls { get; private set; }

        public List<string[]> Commands { get; } = new();

        public IVirshClient CreateClient()
        {
            return new VirshClient(Options.Create(new LibvirtOptions()), RunAsync);
        }

        private Task<string> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert(file == "virsh", "The fake executor never permits qemu-img or any other host process.");
            Assert(arguments.Count > 2 && arguments[0] == "--connect", "All fake virsh commands retain the configured connection prefix.");
            string[] command = arguments.Skip(2).ToArray();
            Commands.Add(command);
            string output = command[0] switch
            {
                "list" => "existing\n",
                "dominfo" => "Name: existing\nUUID: " + _uuid + "\nId: 3\nOS Type: hvm\nState: running\nCPU(s): 4\nMax memory: 8388608 KiB\nUsed memory: 8388608 KiB\nPersistent: yes",
                "dumpxml" when command.Contains("--inactive", StringComparer.Ordinal) => PersistentXml,
                "dumpxml" => LiveXml,
                "metadata" => SetMarker(command),
                _ => throw new InvalidOperationException("Unexpected virsh command in fake executor: " + command[0]),
            };
            return Task.FromResult(output);
        }

        private string SetMarker(string[] arguments)
        {
            Assert(arguments.Contains("--config", StringComparer.Ordinal) && !arguments.Contains("--live", StringComparer.Ordinal), "Adoption metadata mutation is persistent only.");
            int markerIndex = Array.IndexOf(arguments, "--set");
            Assert(markerIndex >= 0 && markerIndex + 1 < arguments.Length, "The persistent marker is supplied to virsh metadata.");
            PersistentXml = WithMetadata(PersistentXml, arguments[markerIndex + 1]);
            MarkerCalls++;
            return string.Empty;
        }
    }
}

extern alias ClusterApp;

using ClusterApp::Cluster.Models.Options;
using ClusterApp::Cluster.Services;
using Microsoft.Extensions.Options;

public static class VmLifecyclePhase1BRegressionTests
{
    public static async Task RunAsync()
    {
        TestTemplateMetadataAndStartGuard();
        await TestTemplateStartBlockedInVirshClientAsync();
        TestHardwareOptionsXmlRoundTrip();
        Console.WriteLine("PASS Phase 1B lifecycle: template guard, hardware options XML, boot order, BIOS, machine & CPU mode");
    }

    private static void TestTemplateMetadataAndStartGuard()
    {
        const string uuid = "55555555-6666-7777-8888-999999999999";
        string domainXml = $"""
            <domain type='kvm'>
              <name>tpl-debian</name>
              <uuid>{uuid}</uuid>
              <memory unit='KiB'>1048576</memory>
              <currentMemory unit='KiB'>1048576</currentMemory>
              <vcpu>2</vcpu>
              <metadata>
                <kvmcontrol:managed xmlns:kvmcontrol='urn:kvmcontrol:managed' version='1'>{uuid}</kvmcontrol:managed>
              </metadata>
            </domain>
            """;

        Assert(!VmTemplateMetadata.Read(domainXml, uuid).IsTemplate, "Fresh domain must not be a template.");
        string marked = VmTemplateMetadata.Mark(domainXml, "tpl-debian", uuid, DateTimeOffset.UtcNow);
        VmTemplateState state = VmTemplateMetadata.Read(marked, uuid);
        Assert(state.IsTemplate && !string.IsNullOrEmpty(state.MarkedAtUtc), "Marked domain must read back as a template.");
        Assert(!VmTemplateMetadata.Read(marked, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee").IsTemplate, "Template metadata must bind to exact UUID.");
    }

    private static async Task TestTemplateStartBlockedInVirshClientAsync()
    {
        const string uuid = "66666666-7777-8888-9999-aaaaaaaaaaaa";
        string baseXml = $"""
            <domain type='kvm'>
              <name>tpl-ubuntu</name>
              <uuid>{uuid}</uuid>
              <memory unit='KiB'>1048576</memory>
              <currentMemory unit='KiB'>1048576</currentMemory>
              <vcpu>2</vcpu>
              <metadata>
                <kvmcontrol:managed xmlns:kvmcontrol='urn:kvmcontrol:managed' version='1'>{uuid}</kvmcontrol:managed>
              </metadata>
            </domain>
            """;
        string templateXml = VmTemplateMetadata.Mark(baseXml, "tpl-ubuntu", uuid, DateTimeOffset.UtcNow);
        VirshClient client = new(
            Options.Create(new LibvirtOptions { Uri = "qemu:///system" }),
            (_, args, _) =>
            {
                if (args.Contains("dominfo"))
                {
                    return Task.FromResult($"Id: -1\nName: tpl-ubuntu\nUUID: {uuid}\nState: shut off\nMax memory: 1048576 KiB\nUsed memory: 0 KiB\nCPU(s): 2\nPersistent: yes");
                }

                if (args.Contains("dumpxml"))
                {
                    return Task.FromResult(templateXml);
                }

                return Task.FromResult(string.Empty);
            });

        bool blocked = false;
        try
        {
            await client.ChangePowerStateAsync("tpl-ubuntu", VirshPowerAction.Start, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            blocked = true;
        }

        Assert(blocked, "Template virtual machines must refuse start power actions.");
    }

    private static void TestHardwareOptionsXmlRoundTrip()
    {
        const string uuid = "77777777-8888-9999-aaaa-bbbbbbbbbbbb";
        const string xml = $"""
            <domain type='kvm'>
              <name>vm-hw</name>
              <uuid>{uuid}</uuid>
              <memory unit='KiB'>2097152</memory>
              <currentMemory unit='KiB'>2097152</currentMemory>
              <vcpu>2</vcpu>
              <os>
                <type arch='x86_64' machine='q35'>hvm</type>
                <loader readonly='yes' type='pflash'>/usr/share/OVMF/OVMF_CODE.fd</loader>
                <nvram>/tmp/OVMF_VARS.fd</nvram>
                <boot dev='hd'/>
              </os>
              <cpu mode='host-passthrough'/>
              <devices>
                <disk type='file' device='disk'>
                  <source file='/tmp/disk.qcow2'/>
                  <target dev='vda' bus='virtio'/>
                </disk>
              </devices>
            </domain>
            """;

        VmHardwareOptionsSnapshot before = VmHardwareOptionsXml.Read(xml, "vm-hw", uuid);
        Assert(before.Bios == "ovmf" && before.MachineType == "q35" && before.CpuMode == "host-passthrough", "Initial hardware snapshot must match domain XML.");
        Assert(before.BootOrder.SequenceEqual(["hd"]), "Initial boot order must be [hd].");

        string updated = VmHardwareOptionsXml.Apply(
            xml,
            "vm-hw",
            uuid,
            new VmHardwareOptionsUpdate(before.Revision, ["cdrom", "hd", "network"], "pc", "seabios", "custom", "Skylake-Server"),
            "/usr/share/OVMF/OVMF_CODE.fd",
            "/usr/share/OVMF/OVMF_VARS.fd",
            "/tmp/OVMF_VARS.fd");
        VmHardwareOptionsSnapshot after = VmHardwareOptionsXml.Read(updated, "vm-hw", uuid);
        Assert(after.Bios == "seabios" && after.MachineType == "pc", "BIOS and machine type must update cleanly.");
        Assert(after.CpuMode == "custom" && after.CpuModel == "Skylake-Server", "Custom CPU model must round-trip.");
        Assert(after.BootOrder.SequenceEqual(["cdrom", "hd", "network"]), "Boot order must update cleanly.");

        // Stale revision must be refused.
        bool staleRejected = false;
        try
        {
            VmHardwareOptionsXml.Apply(
                updated,
                "vm-hw",
                uuid,
                new VmHardwareOptionsUpdate(before.Revision, ["hd"], null, null, null, null),
                "/usr/share/OVMF/OVMF_CODE.fd",
                "/usr/share/OVMF/OVMF_VARS.fd",
                null);
        }
        catch (InvalidOperationException)
        {
            staleRejected = true;
        }

        Assert(staleRejected, "Stale hardware revision must be rejected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

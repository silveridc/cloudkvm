using Cluster.Interface;
using Kvm.Protos;
using System.Diagnostics;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed class GuestNetworkReader(IVirshClient virsh, string uri, Func<ProcessStartInfo, CancellationToken, Task<ReadOnlyMemory<byte>>>? runner = null)
{
    internal const string ChannelName = "org.qemu.guest_agent.0";
    private const string _query = """{"execute":"guest-network-get-interfaces"}""";
    private const int _maxBytes = 64 * 1024;

    public async Task<VirtualMachineNetworkReply> ReadAsync(string name, Guid uuid, CancellationToken cancellationToken)
    {
        // Every lookup, including the existing ownership/manifest check, targets the same UUID.
        string reference = uuid.ToString("D");
        VirshVirtualMachine vm = await virsh.GetVirtualMachineAsync(reference, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (uuid == Guid.Empty || vm.Name != name || !reference.Equals(vm.Uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The managed virtual machine identity changed.");
        }

        VirshDomainXml domain = await virsh.DumpXmlAsync(reference, inactive: vm.Persistent && vm.State == VirshVirtualMachineState.Shutoff, cancellationToken);
        XElement root = XElement.Parse(domain.Xml);
        if (root.Element("name")?.Value != name || !reference.Equals(root.Element("uuid")?.Value, StringComparison.OrdinalIgnoreCase)
            || (VirtualMachineOwnershipPolicy.HasMarker(domain.Xml) && VirtualMachineOwnershipPolicy.GetOwnership(domain.Xml) == VirtualMachineOwnership.None))
        {
            throw new InvalidOperationException("The domain definition identity changed.");
        }

        XElement? devices = root.Element("devices");
        XElement? nic = devices?.Elements("interface").FirstOrDefault();
        string? bridge = nic?.Element("source")?.Attribute("bridge")?.Value;
        VirtualMachineNetworkReply reply = new()
        {
            Name = name,
            Uuid = reference,
            Mac = GuestNetworkParser.Mac(nic?.Element("mac")?.Attribute("address")?.Value),
            Bridge = GuestNetworkParser.IsDeviceName(bridge) ? bridge : string.Empty,
            GuestAgent = "offline",
        };
        if (vm.State is VirshVirtualMachineState.Running or VirshVirtualMachineState.Blocked)
        {
            XElement? target = devices?.Elements("channel").Elements("target").FirstOrDefault(element =>
                element.Attribute("type")?.Value == "virtio" && element.Attribute("name")?.Value == ChannelName);
            reply.GuestAgent = target switch
            {
                null => "notConfigured",
                _ when target.Attribute("state")?.Value == "disconnected" => "unavailable",
                _ => await ObserveAsync(reference, reply, cancellationToken),
            };
        }

        cancellationToken.ThrowIfCancellationRequested();
        reply.ObservedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return reply;
    }

    private async Task<string> ObserveAsync(string uuid, VirtualMachineNetworkReply reply, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new("virsh")
        {
            ArgumentList = { "--connect", uri, "qemu-agent-command", uuid, "--timeout", "2", _query },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            ReadOnlyMemory<byte> output = await (runner ?? RunAsync)(start, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (output.Length > _maxBytes)
            {
                return "unavailable";
            }

            reply.Interfaces.AddRange(GuestNetworkParser.Parse(output));
            return "online";
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The guest controls both the payload and errors. Never log or forward either stream.
            reply.Interfaces.Clear();
            return "unavailable";
        }
    }

    private static async Task<ReadOnlyMemory<byte>> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process process = Process.Start(start) ?? throw new InvalidOperationException();
        try
        {
            byte[] output = new byte[_maxBytes + 1];
            byte[] error = new byte[4097];
            Task<int> stdout = ReadBoundedAsync(process.StandardOutput.BaseStream, output, cancellationToken);
            Task<int> stderr = ReadBoundedAsync(process.StandardError.BaseStream, error, cancellationToken);

            // Either pipe may fill while the other stays open. Fail fast and kill on overflow or timeout.
            Task<int> first = await Task.WhenAny(stdout, stderr).WaitAsync(cancellationToken);
            await first;
            await Task.WhenAll(stdout, stderr).WaitAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 ? output.AsMemory(0, await stdout) : throw new InvalidDataException();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static async Task<int> ReadBoundedAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        return count < buffer.Length ? count : throw new InvalidDataException();
    }
}

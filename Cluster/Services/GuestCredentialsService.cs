using Cluster.Interface;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Cluster.Services;

public sealed record GuestCredentialsResetResult(
    string Name,
    string Uuid,
    string GuestAgent,
    bool PasswordApplied,
    bool SshKeysApplied);

// Updates guest password and SSH authorized_keys through qemu-guest-agent without a shell.
// Passwords and guest stdout/stderr are never logged or echoed in exceptions.
public sealed class GuestCredentialsService(
    IVirshClient virsh,
    IOptions<Models.Options.LibvirtOptions> libvirtOptions,
    Func<ProcessStartInfo, CancellationToken, Task<ReadOnlyMemory<byte>>>? runner = null)
{
    private const int _maxResponseBytes = 64 * 1024;
    private static readonly Regex _userNamePattern = new("^[a-z_][a-z0-9_-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _sshKeyPattern = new("^(ssh-(ed25519|rsa)|ecdsa-sha2-[A-Za-z0-9-]+) [A-Za-z0-9+/=]+(?: [^\\r\\n]*)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<GuestCredentialsResetResult> ResetAsync(
        string name,
        string expectedUuid,
        string userName,
        string? password,
        IReadOnlyList<string> sshAuthorizedKeys,
        CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateInput(userName, password, sshAuthorizedKeys);

        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");
        VirshVirtualMachine vm = await virsh.GetVirtualMachineAsync(canonicalUuid, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (vm.Name != name || !string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The managed virtual machine identity changed.");
        }

        if (vm.State is not (VirshVirtualMachineState.Running or VirshVirtualMachineState.Blocked))
        {
            return new GuestCredentialsResetResult(name, canonicalUuid, "offline", false, false);
        }

        VirshDomainXml domain = await virsh.DumpXmlAsync(canonicalUuid, inactive: false, cancellationToken);
        XElement root = XElement.Parse(domain.Xml);
        XElement? channelTarget = root.Element("devices")?.Elements("channel").Elements("target").FirstOrDefault(element =>
            element.Attribute("type")?.Value == "virtio" && element.Attribute("name")?.Value == GuestNetworkReader.ChannelName);
        if (channelTarget is null)
        {
            return new GuestCredentialsResetResult(name, canonicalUuid, "notConfigured", false, false);
        }

        if (channelTarget.Attribute("state")?.Value == "disconnected")
        {
            return new GuestCredentialsResetResult(name, canonicalUuid, "unavailable", false, false);
        }

        bool passwordApplied = false;
        if (password is not null)
        {
            string payload = JsonSerializer.Serialize(new GuestSetPasswordCommand(
                "guest-set-user-password",
                new GuestSetPasswordArguments(userName, Convert.ToBase64String(Encoding.UTF8.GetBytes(password)), false)));
            if (!await TryExecuteAgentCommandAsync(canonicalUuid, payload, cancellationToken))
            {
                return new GuestCredentialsResetResult(name, canonicalUuid, "unavailable", false, false);
            }

            passwordApplied = true;
        }

        bool sshKeysApplied = false;
        if (sshAuthorizedKeys.Count > 0)
        {
            string authorizedKeysPath = userName == "root"
                ? "/root/.ssh/authorized_keys"
                : $"/home/{userName}/.ssh/authorized_keys";
            string content = string.Join('\n', sshAuthorizedKeys) + "\n";
            if (!await TryWriteGuestFileAsync(canonicalUuid, authorizedKeysPath, content, cancellationToken))
            {
                return new GuestCredentialsResetResult(name, canonicalUuid, "unavailable", passwordApplied, false);
            }

            sshKeysApplied = true;
        }

        return new GuestCredentialsResetResult(name, canonicalUuid, "online", passwordApplied, sshKeysApplied);
    }

    internal static void ValidateInput(string userName, string? password, IReadOnlyList<string> sshAuthorizedKeys)
    {
        if (!_userNamePattern.IsMatch(userName))
        {
            throw new ArgumentException("Guest username is invalid.", nameof(userName));
        }

        bool hasPassword = password is not null;
        bool hasKeys = sshAuthorizedKeys.Count > 0;
        if (!hasPassword && !hasKeys)
        {
            throw new ArgumentException("Specify a password, SSH authorized keys, or both.");
        }

        if (password is not null && (password.Length is < 8 or > 256 || password.Any(ch => ch is '\0' or '\r' or '\n')))
        {
            throw new ArgumentException("Password must be 8-256 single-line characters.", nameof(password));
        }

        if (sshAuthorizedKeys.Count > 32 || sshAuthorizedKeys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 8192 || !_sshKeyPattern.IsMatch(key)))
        {
            throw new ArgumentException("SSH authorized keys are invalid.", nameof(sshAuthorizedKeys));
        }
    }

    private async Task<bool> TryWriteGuestFileAsync(string uuid, string path, string content, CancellationToken cancellationToken)
    {
        string openPayload = JsonSerializer.Serialize(new GuestFileOpenCommand("guest-file-open", new GuestFileOpenArguments(path, "w")));
        ReadOnlyMemory<byte>? opened = await TrySendAgentCommandAsync(uuid, openPayload, cancellationToken);
        if (opened is null)
        {
            return false;
        }

        long handle;
        try
        {
            using JsonDocument document = JsonDocument.Parse(opened.Value);
            if (!document.RootElement.TryGetProperty("return", out JsonElement returnValue) || !returnValue.TryGetInt64(out handle))
            {
                return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        try
        {
            string writePayload = JsonSerializer.Serialize(new GuestFileWriteCommand(
                "guest-file-write",
                new GuestFileWriteArguments(handle, Convert.ToBase64String(Encoding.UTF8.GetBytes(content)))));
            return await TryExecuteAgentCommandAsync(uuid, writePayload, cancellationToken);
        }
        finally
        {
            using CancellationTokenSource closeTimeout = new(TimeSpan.FromSeconds(3));
            string closePayload = JsonSerializer.Serialize(new GuestFileCloseCommand("guest-file-close", new GuestFileCloseArguments(handle)));
            _ = await TryExecuteAgentCommandAsync(uuid, closePayload, closeTimeout.Token);
        }
    }

    private async Task<bool> TryExecuteAgentCommandAsync(string uuid, string jsonPayload, CancellationToken cancellationToken)
    {
        return await TrySendAgentCommandAsync(uuid, jsonPayload, cancellationToken) is not null;
    }

    private async Task<ReadOnlyMemory<byte>?> TrySendAgentCommandAsync(string uuid, string jsonPayload, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new("virsh")
        {
            ArgumentList = { "--connect", libvirtOptions.Value.Uri, "qemu-agent-command", uuid, "--timeout", "5", jsonPayload },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            ReadOnlyMemory<byte> output = await (runner ?? RunAsync)(start, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            return output.Length <= _maxResponseBytes ? output : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Never log guest agent payloads or errors; they may reflect sensitive credentials.
            return null;
        }
    }

    private static async Task<ReadOnlyMemory<byte>> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process process = Process.Start(start) ?? throw new InvalidOperationException();
        try
        {
            byte[] output = new byte[_maxResponseBytes + 1];
            byte[] error = new byte[4097];
            Task<int> stdout = ReadBoundedAsync(process.StandardOutput.BaseStream, output, cancellationToken);
            Task<int> stderr = ReadBoundedAsync(process.StandardError.BaseStream, error, cancellationToken);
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

    private sealed record GuestSetPasswordCommand(string execute, GuestSetPasswordArguments arguments);

    private sealed record GuestSetPasswordArguments(string username, string password, bool crypted);

    private sealed record GuestFileOpenCommand(string execute, GuestFileOpenArguments arguments);

    private sealed record GuestFileOpenArguments(string path, string mode);

    private sealed record GuestFileWriteCommand(string execute, GuestFileWriteArguments arguments);

    private sealed record GuestFileWriteArguments(long handle, string buf_b64);

    private sealed record GuestFileCloseCommand(string execute, GuestFileCloseArguments arguments);

    private sealed record GuestFileCloseArguments(long handle);
}

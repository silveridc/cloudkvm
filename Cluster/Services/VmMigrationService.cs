using Cluster.Interface;
using Cluster.Models.Options;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed record MigrationPreflightResult(
    string Name,
    string Uuid,
    bool Allowed,
    IReadOnlyList<string> Blockers,
    int PassthroughDeviceCount);

public sealed record MigrationExecutionResult(
    string Name,
    string Uuid,
    string TargetUri,
    bool Live,
    bool Completed);

// Performs compatibility preflight and controlled libvirt migration.
// Automatically blocks live migration when passthrough devices are attached.
public sealed class VmMigrationService(
    IOptions<MigrationOptions> options,
    IOptions<LibvirtOptions> libvirtOptions,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const int _commandTimeoutSeconds = 900;
    private static readonly Regex _targetUriPattern = new("^qemu\\+(ssh|tls)://[A-Za-z0-9._-]+(:[0-9]{1,5})?(/system)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<MigrationPreflightResult> PreflightAsync(
        string name,
        string expectedUuid,
        string targetUri,
        bool live,
        CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                List<string> blockers = [];
                if (!options.Value.Enabled)
                {
                    blockers.Add("Migration is disabled on this node.");
                }

                if (!IsAllowedTargetUri(targetUri, options.Value.AllowedTargetPrefixes))
                {
                    blockers.Add("Target libvirt URI is not allowed or malformed.");
                }

                VirshVirtualMachine? vm = await virshClient.GetVirtualMachineAsync(name, token);
                if (vm is null)
                {
                    throw new VirtualMachineNotFoundException(name);
                }

                if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
                {
                    blockers.Add("Virtual machine UUID does not match.");
                }

                VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, token);
                if (ownership != VirtualMachineOwnership.Full)
                {
                    blockers.Add("Only natively managed virtual machines can be migrated.");
                }

                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
                {
                    blockers.Add("Template virtual machines cannot be migrated.");
                }

                if (await virshClient.HasDomainSnapshotsAsync(canonicalUuid, token))
                {
                    blockers.Add("Virtual machine snapshots prevent migration.");
                }

                int hostdevCount = HostPassthroughService.CountHostdevs(inactive.Xml);
                if (live && hostdevCount > 0)
                {
                    blockers.Add("Attached PCI/USB passthrough devices block live migration.");
                }

                if (live && vm.State != VirshVirtualMachineState.Running)
                {
                    blockers.Add("Live migration requires the virtual machine to be running.");
                }

                return new MigrationPreflightResult(vm.Name, vm.Uuid, blockers.Count == 0, blockers, hostdevCount);
            },
            cancellationToken);
    }

    public async Task<MigrationExecutionResult> MigrateAsync(
        string name,
        string expectedUuid,
        string targetUri,
        bool live,
        bool copyStorageAll,
        CancellationToken cancellationToken)
    {
        MigrationPreflightResult preflight = await PreflightAsync(name, expectedUuid, targetUri, live, cancellationToken);
        if (!preflight.Allowed)
        {
            throw new InvalidOperationException(string.Join(" ", preflight.Blockers));
        }

        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");
        return await lockManager.RunAsync(
            name,
            async token =>
            {
                List<string> args = ["-c", libvirtOptions.Value.Uri, "migrate"];
                if (live)
                {
                    args.Add("--live");
                }

                args.Add("--persistent");
                args.Add("--undefinesource");
                if (copyStorageAll)
                {
                    args.Add("--copy-storage-all");
                }

                args.Add(canonicalUuid);
                args.Add(targetUri.Trim());

                ProcessStartInfo startInfo = new("virsh")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (string arg in args)
                {
                    startInfo.ArgumentList.Add(arg);
                }

                ExternalCommandResult result = runner is not null
                    ? await runner(startInfo, token)
                    : await RunProcessAsync(startInfo, token);
                if (result.ExitCode != 0)
                {
                    throw new VirshCommandException(result.ExitCode, "Virtual machine migration failed.");
                }

                return new MigrationExecutionResult(preflight.Name, preflight.Uuid, targetUri.Trim(), live, Completed: true);
            },
            cancellationToken);
    }

    internal static bool IsAllowedTargetUri(string? targetUri, IReadOnlyList<string> allowedPrefixes)
    {
        string trimmed = (targetUri ?? string.Empty).Trim();
        if (!_targetUriPattern.IsMatch(trimmed))
        {
            return false;
        }

        return allowedPrefixes.Any(prefix => !string.IsNullOrWhiteSpace(prefix) && trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<ExternalCommandResult> RunProcessAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start virsh.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            throw;
        }

        return new ExternalCommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }
}

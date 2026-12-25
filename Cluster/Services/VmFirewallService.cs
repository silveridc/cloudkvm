using Cluster.Interface;
using Cluster.Models.Options;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed record VmFirewallRuleSpec(
    string RuleId,
    string Direction,
    string Protocol,
    string PortRange,
    string Cidr,
    string Action,
    int Priority,
    bool Enabled);

public sealed record VmFirewallApplyResult(
    string Name,
    string Uuid,
    int AppliedCount,
    bool NftApplied);

// Manages per-VM firewall rules using an isolated nftables inet table (never touches host tables).
public sealed class VmFirewallService(
    IOptions<FirewallOptions> options,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const int _commandTimeoutSeconds = 30;
    private static readonly Regex _tablePattern = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _portPattern = new("^(\\d{1,5})(?:-(\\d{1,5}))?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _ruleIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<VmFirewallApplyResult> ApplyRulesAsync(
        string name,
        string expectedUuid,
        IReadOnlyList<VmFirewallRuleSpec> rules,
        CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        if (rules.Count > 200)
        {
            throw new ArgumentException("At most 200 firewall rules per virtual machine are supported.", nameof(rules));
        }

        List<VmFirewallRuleSpec> validated = [];
        foreach (VmFirewallRuleSpec rule in rules)
        {
            validated.Add(ValidateRule(rule));
        }

        VmFirewallRuleSpec[] ordered = validated
            .OrderBy(item => item.Priority)
            .ThenBy(item => item.RuleId, StringComparer.Ordinal)
            .ToArray();

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(name, token)
                    ?? throw new VirtualMachineNotFoundException(name);
                if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The virtual machine UUID does not match.");
                }

                string stateDir = Path.GetFullPath(options.Value.StateDirectory);
                Directory.CreateDirectory(stateDir);
                string filePath = Path.Combine(stateDir, $"{canonicalUuid}.json");
                string tempPath = $"{filePath}.tmp-{Guid.NewGuid():N}";
                await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(ordered, _json), new UTF8Encoding(false), token);
                File.Move(tempPath, filePath, overwrite: true);

                int enabledCount = ordered.Count(item => item.Enabled);
                if (!options.Value.Enabled)
                {
                    return new VmFirewallApplyResult(vm.Name, vm.Uuid, enabledCount, NftApplied: false);
                }

                string tableName = ValidateTableName(options.Value.TableName);
                string chainName = $"vm_{canonicalUuid.Replace("-", string.Empty, StringComparison.Ordinal)[..16]}";
                string script = BuildNftScript(tableName, chainName, ordered);
                bool applied = await ApplyNftScriptAsync(script, token);
                return new VmFirewallApplyResult(vm.Name, vm.Uuid, enabledCount, NftApplied: applied);
            },
            cancellationToken);
    }

    internal static VmFirewallRuleSpec ValidateRule(VmFirewallRuleSpec rule)
    {
        if (string.IsNullOrWhiteSpace(rule.RuleId) || !_ruleIdPattern.IsMatch(rule.RuleId))
        {
            throw new ArgumentException("Firewall rule ID is invalid.", nameof(rule));
        }

        string direction = rule.Direction.Trim().ToLowerInvariant();
        if (direction is not ("in" or "out"))
        {
            throw new ArgumentException("Firewall direction must be 'in' or 'out'.", nameof(rule));
        }

        string protocol = rule.Protocol.Trim().ToLowerInvariant();
        if (protocol is not ("tcp" or "udp" or "icmp" or "any"))
        {
            throw new ArgumentException("Firewall protocol must be tcp, udp, icmp, or any.", nameof(rule));
        }

        string portRange = rule.PortRange.Trim();
        if (portRange.Length > 0)
        {
            if (protocol is not ("tcp" or "udp"))
            {
                throw new ArgumentException("Port range is only valid for tcp or udp rules.", nameof(rule));
            }

            Match match = _portPattern.Match(portRange);
            if (!match.Success)
            {
                throw new ArgumentException("Firewall port range is invalid.", nameof(rule));
            }

            int start = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            int end = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : start;
            if (start is < 1 or > 65535 || end is < 1 or > 65535 || end < start)
            {
                throw new ArgumentException("Firewall port range must be within 1-65535.", nameof(rule));
            }
        }

        string cidr = rule.Cidr.Trim();
        if (cidr.Length > 0)
        {
            ValidateCidr(cidr);
        }

        string action = rule.Action.Trim().ToLowerInvariant();
        if (action is not ("accept" or "drop"))
        {
            throw new ArgumentException("Firewall action must be 'accept' or 'drop'.", nameof(rule));
        }

        if (rule.Priority is < 1 or > 10000)
        {
            throw new ArgumentException("Firewall priority must be between 1 and 10000.", nameof(rule));
        }

        return rule with { Direction = direction, Protocol = protocol, PortRange = portRange, Cidr = cidr, Action = action };
    }

    internal static string BuildNftScript(string tableName, string chainName, IReadOnlyList<VmFirewallRuleSpec> rules)
    {
        StringBuilder builder = new();
        builder.Append("add table inet ").Append(tableName).Append('\n');
        builder.Append("add chain inet ").Append(tableName).Append(' ').Append(chainName).Append('\n');
        builder.Append("flush chain inet ").Append(tableName).Append(' ').Append(chainName).Append('\n');
        foreach (VmFirewallRuleSpec rule in rules.Where(item => item.Enabled).OrderBy(item => item.Priority))
        {
            builder.Append("add rule inet ").Append(tableName).Append(' ').Append(chainName);
            if (!string.IsNullOrEmpty(rule.Cidr))
            {
                string family = rule.Cidr.Contains(':') ? "ip6" : "ip";
                string dirKey = rule.Direction == "in" ? "saddr" : "daddr";
                builder.Append(' ').Append(family).Append(' ').Append(dirKey).Append(' ').Append(rule.Cidr);
            }

            if (rule.Protocol != "any")
            {
                builder.Append(' ').Append(rule.Protocol);
                if (!string.IsNullOrEmpty(rule.PortRange))
                {
                    builder.Append(" dport ").Append(rule.PortRange);
                }
            }

            builder.Append(' ').Append(rule.Action).Append('\n');
        }

        return builder.ToString();
    }

    private static string ValidateTableName(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName) || !_tablePattern.IsMatch(tableName))
        {
            throw new InvalidOperationException("Configured nftables table name is invalid.");
        }

        return tableName;
    }

    private static void ValidateCidr(string cidr)
    {
        string[] parts = cidr.Split('/', 2);
        if (!IPAddress.TryParse(parts[0], out IPAddress? ip))
        {
            throw new ArgumentException("Firewall CIDR address is invalid.", nameof(cidr));
        }

        int maxPrefix = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out int prefix) || prefix < 0 || prefix > maxPrefix))
        {
            throw new ArgumentException("Firewall CIDR prefix is invalid.", nameof(cidr));
        }
    }

    private async Task<bool> ApplyNftScriptAsync(string script, CancellationToken cancellationToken)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"kvmfw-{Guid.NewGuid():N}.nft");
        await File.WriteAllTextAsync(tempFile, script, new UTF8Encoding(false), cancellationToken);
        try
        {
            ProcessStartInfo startInfo = new("nft")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add(tempFile);
            ExternalCommandResult result = runner is not null
                ? await runner(startInfo, cancellationToken)
                : await RunProcessAsync(startInfo, cancellationToken);
            return result.ExitCode == 0;
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private static async Task<ExternalCommandResult> RunProcessAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start nft.");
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

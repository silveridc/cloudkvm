extern alias ClusterApp;

using Control.Controllers;
using Control.Interface;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Control.Services;
using Grpc.Core;
using Kvm.Protos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AgentCommandResult = ClusterApp::Cluster.Services.HostDiagnosticsCommandResult;
using AgentDiagnostics = ClusterApp::Cluster.Services.HostDiagnosticsService;
using AgentReply = ClusterApp::Kvm.Protos.HostDiagnosticsReply;

public static class HostDiagnosticsRegressionTests
{
    private const string _secret = "secret=password-token-DO-NOT-RETURN";
    private static readonly string[] _units = ["libvirtd.service", "virtqemud.service", "virtnetworkd.service", "websockify.service"];
    private static readonly AdminActor _admin = new("admin", "admin", "Admin", "administrator", true, []);

    public static async Task RunAsync()
    {
        await VerifyCollectionAsync();
        await VerifyFailuresAsync();
        await VerifyLimitsAsync();
        await VerifyStreamBoundsAsync();
        await VerifyControlAsync();
        await VerifyOwnedProcessTreeAsync();
        Console.WriteLine("PASS host diagnostics: fixed read commands, structured allowlists, bounds, tool failure, timeout/cancellation, owned process cleanup, authorization, pinned identity and audit ordering");
    }

    private static async Task VerifyCollectionAsync()
    {
        ConcurrentBag<ProcessStartInfo> commands = [];
        AgentDiagnostics service = new((start, token) =>
        {
            commands.Add(start);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Success(start, Journal()));
        });
        AgentReply reply = await service.ReadAsync(null, null, default);
        Assert(reply is { Minutes: 15, Lines: 100, SystemdStatus: "available", JournalStatus: "available", Truncated: false }, "Defaults and availability must describe actual tool results.");
        Assert(reply.Units.Count == 4 && reply.Journal.Single() is { Category: "error", Priority: 3 }, "Return fixed structured states and priority categories.");
        Assert(!JsonSerializer.Serialize(reply).Contains(_secret, StringComparison.Ordinal), "Never emit journal MESSAGE, metadata secrets or arbitrary fields.");
        Assert(commands.Count == 5, "Exactly four fixed unit reads and one journal read are permitted.");
        Assert(HostDiagnosticsRequest.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Name).SequenceEqual(new[] { "minutes", "lines" }), "RPC input cannot select units, filters or executables.");
        foreach (ProcessStartInfo start in commands)
        {
            string[] arguments = start.ArgumentList.ToArray();
            Assert(!start.UseShellExecute && start.RedirectStandardOutput && start.RedirectStandardError && start.CreateNoWindow && start.Arguments.Length == 0, "Arguments must use ArgumentList with redirected pipes and no shell.");
            Assert(start.Environment.Count == 4 && start.Environment["LC_ALL"] == "C", "Do not inherit service credentials or remote bus overrides.");
            if (start.FileName == "/usr/bin/systemctl")
            {
                Assert(
                    arguments[..^1].SequenceEqual(new[] { "show", "--no-pager", "--all", "--property=Id,LoadState,ActiveState,SubState", "--" })
                    && _units.Contains(arguments[^1], StringComparer.Ordinal),
                    "Only fixed unit properties may be queried.");
            }
            else
            {
                Assert(
                    start.FileName == "/usr/bin/journalctl" && arguments.Length == 13 && arguments[0] == "--no-pager" && arguments[1] == "--output=json"
                    && arguments[2] == "--output-fields=__REALTIME_TIMESTAMP,_SYSTEMD_UNIT,PRIORITY"
                    && arguments[3] == "--since" && arguments[5] == "--until" && arguments[7] == "--lines" && arguments[8] == "100"
                    && arguments[9..].SequenceEqual(_units.Select(unit => "--unit=" + unit)),
                    "Journal filters, selected fields and row budget must be fixed.");
                long since = long.Parse(arguments[4][1..], System.Globalization.CultureInfo.InvariantCulture);
                long until = long.Parse(arguments[6][1..], System.Globalization.CultureInfo.InvariantCulture);
                Assert(until - since == 900, "The default journal window is exactly fifteen minutes.");
            }
        }

        AgentDiagnostics hostile = new((start, _) => Task.FromResult(start.FileName.EndsWith("systemctl", StringComparison.Ordinal)
            ? new AgentCommandResult(0, $"Id={start.ArgumentList[^1]}\nLoadState=loaded\nActiveState={_secret}\nSubState=https://user:password@host/token\n")
            : new AgentCommandResult(0, Journal())));
        AgentReply filtered = await hostile.ReadAsync(1, 1, default);
        Assert(
            filtered.SystemdStatus == "unavailable" && filtered.Units.All(unit => unit.ActiveState == "unknown" && unit.SubState == "unknown")
            && filtered.Truncated && filtered.Journal.Count == 1 && !JsonSerializer.Serialize(filtered).Contains("password", StringComparison.Ordinal),
            "Untrusted property values cannot become host health or leak through output.");
    }

    private static async Task VerifyFailuresAsync()
    {
        foreach (Func<ProcessStartInfo, CancellationToken, Task<AgentCommandResult>> runner in new Func<ProcessStartInfo, CancellationToken, Task<AgentCommandResult>>[]
        {
            (_, _) => Task.FromException<AgentCommandResult>(new System.ComponentModel.Win32Exception(_secret)),
            (_, _) => Task.FromResult(new AgentCommandResult(1, _secret, true)),
            (_, _) => Task.FromResult(new AgentCommandResult(0, string.Empty, true)),
            (_, _) => Task.FromResult(new AgentCommandResult(0, _secret)),
        })
        {
            AgentReply reply = await new AgentDiagnostics(runner).ReadAsync(null, null, default);
            Assert(
                reply is { SystemdStatus: "unavailable", JournalStatus: "unavailable" } && reply.Journal.Count == 0
                && !JsonSerializer.Serialize(reply).Contains(_secret, StringComparison.Ordinal),
                "Missing tools, nonzero exits, denied journals and malformed output are unavailable without raw errors.");
        }

        AgentReply missing = await new AgentDiagnostics((start, _) => Task.FromResult(
            start.FileName.EndsWith("systemctl", StringComparison.Ordinal)
                ? new AgentCommandResult(0, $"Id={start.ArgumentList[^1]}\nLoadState=not-found\nActiveState=inactive\nSubState=dead\n")
                : new AgentCommandResult(0, string.Empty))).ReadAsync(null, null, default);
        Assert(missing.Units.All(unit => unit.Availability == "notFound"), "A missing unit must never be reported as healthy or active.");

        AgentDiagnostics timeout = new(
            async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new AgentCommandResult(0, string.Empty);
            },
            TimeSpan.FromMilliseconds(30));
        AgentReply timedOut = await timeout.ReadAsync(null, null, default);
        Assert(timedOut is { SystemdStatus: "timedOut", JournalStatus: "timedOut" }, "Command timeouts are explicit and independent from caller cancellation.");
        using CancellationTokenSource cancellation = new();
        AgentDiagnostics cancelled = new(async (_, token) =>
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgentCommandResult(0, string.Empty);
        });
        await ExpectAsync<OperationCanceledException>(() => cancelled.ReadAsync(null, null, cancellation.Token));

        foreach (string payload in new[] { new string('x', 1025), string.Concat(Enumerable.Repeat(new string('x', 1024) + "\n", 57)) })
        {
            AgentReply bounded = await new AgentDiagnostics((start, _) => Task.FromResult(Success(start, payload))).ReadAsync(null, null, default);
            Assert(bounded is { JournalStatus: "unavailable", Truncated: true } && bounded.Journal.Count == 0, "Reject both overlong lines and excessive total output.");
        }

        AgentReply expired = await new AgentDiagnostics((start, _) => Task.FromResult(Success(start, Journal(DateTimeOffset.UtcNow.AddHours(-2))))).ReadAsync(1, 1, default);
        Assert(expired.Journal.Count == 0 && expired.Truncated, "The returned records must also satisfy the time window.");
        AgentReply tooMany = await new AgentDiagnostics((start, _) => Task.FromResult(Success(start, Journal() + "\n" + Journal()))).ReadAsync(1, 1, default);
        Assert(tooMany.JournalStatus == "unavailable" && tooMany.Journal.Count == 0 && tooMany.Truncated, "Never emit more than the requested journal row limit.");
    }

    private static async Task VerifyLimitsAsync()
    {
        AgentDiagnostics collector = new((_, _) => throw new InvalidOperationException("Limits must reject before process creation."));
        foreach ((int? minutes, int? lines) in new (int?, int?)[] { (0, 100), (-1, 100), (61, 100), (int.MaxValue, 100), (15, 0), (15, -1), (15, 201), (15, int.MaxValue) })
        {
            await ExpectAsync<ArgumentOutOfRangeException>(() => collector.ReadAsync(minutes, lines, default));
            HostDiagnosticsService service = new(null!, null!, null!, NullLogger<HostDiagnosticsService>.Instance);
            Assert((await service.GetAsync("node-a", minutes, lines, _admin, "test", default)).ErrorResult is { StatusCode: 400 }, "HTTP limits reject before directory lookup, audit or RPC.");
        }

        foreach ((int minutes, int lines) in new[] { (1, 1), (60, 200) })
        {
            AgentReply reply = await new AgentDiagnostics((start, _) => Task.FromResult(Success(start, string.Empty))).ReadAsync(minutes, lines, default);
            Assert(reply.Minutes == minutes && reply.Lines == lines, "Both inclusive bounds must be supported.");
        }
    }

    private static async Task VerifyControlAsync()
    {
        MethodInfo action = typeof(HostDiagnosticsController).GetMethod(nameof(HostDiagnosticsController.Get))!;
        Assert(
            action.GetCustomAttribute<HttpGetAttribute>()?.Template == "{node}/diagnostics"
            && action.GetCustomAttribute<AdminSuperAdminAttribute>() is not null
            && await AdminEndpointPermissionsRegressionTests.GetPermissionAsync<HostDiagnosticsController>(nameof(HostDiagnosticsController.Get)) == "inventory.read",
            "The HTTP action must enforce super administrator and scoped inventory permission together.");
        HostDiagnosticsService guarded = new(null!, null!, null!, NullLogger<HostDiagnosticsService>.Instance);
        foreach (AdminActor actor in new[] { _admin with { Role = "reader" }, _admin with { Role = "operator" }, _admin with { Permissions = ["nodes.read"] }, _admin with { AllNodes = false, Nodes = ["other"] } })
        {
            Assert((await guarded.GetAsync("node-a", null, null, actor, "test", default)).ErrorResult is { StatusCode: 403 }, "Neither ordinary node readers nor out-of-scope administrators may read host diagnostics.");
        }

        FixtureClient client = new();
        FixtureFactory factory = new(client);
        List<AuditEntry> audit = [];
        NodeResource node = new("node-id", "node-a", "Node", "https://localhost", null, null, true, true, false, true, 1, default, default, null) { AgentId = "agent-id" };
        bool failStart = true;
        bool failTerminal = false;
        HostDiagnosticsService service = new(
            null!,
            factory,
            null!,
            NullLogger<HostDiagnosticsService>.Instance,
            (name, _) => Task.FromResult(name == "node-a" ? node : throw new InvalidOperationException()),
            (entry, _) =>
            {
                if ((failStart && entry.Outcome == "started") || (failTerminal && entry.Outcome != "started"))
                {
                    throw new IOException(_secret);
                }

                audit.Add(entry);
                return Task.CompletedTask;
            });
        Assert((await service.GetAsync("node-a", null, null, _admin, "trace", default)).ErrorResult is { StatusCode: 503 } && client.Calls == 0, "Audit start failure must prevent every host read.");
        failStart = false;
        client.BeforeRead = () => Assert(audit.Last().Outcome == "started", "Audit must persist before invoking the RPC.");
        AdminServiceResult<HostDiagnosticsResponse> result = await service.GetAsync("node-a", null, null, _admin, "trace", default);
        Assert(
            result.IsSuccess && result.Data is { Node: "node-a", Minutes: 15, Lines: 100 } && client.Calls == 1
            && factory.Identity == (node.Name, node.Id, node.AgentId) && audit.Last().Outcome == "succeeded",
            "Pin directory identity and allow read access in maintenance mode.");
        Assert(
            audit.All(entry => entry.Action == "host.diagnostics.read" && entry.Target == node.Id && entry.CorrelationId == "trace"
            && !entry.Changes!.Contains(_secret, StringComparison.Ordinal)),
            "Audit only bounded request metadata and the fixed node identity.");
        failTerminal = true;
        Assert((await service.GetAsync("node-a", null, null, _admin, "trace", default)).IsSuccess, "Terminal audit failure cannot rewrite the actual read result.");
        client.Failure = new RpcException(new Status(StatusCode.Unavailable, _secret));
        AdminServiceResult<HostDiagnosticsResponse> failure = await service.GetAsync("node-a", null, null, _admin, "trace", default);
        Assert(failure.ErrorResult is { StatusCode: 502 } && !JsonSerializer.Serialize(failure.ErrorResult.Value).Contains(_secret, StringComparison.Ordinal), "Raw RPC errors must never reach HTTP.");
        client.Failure = null;
        client.Hostile = true;
        HostDiagnosticsResponse hostile = (await service.GetAsync("node-a", null, null, _admin, "trace", default)).Data!;
        Assert(!JsonSerializer.Serialize(hostile).Contains(_secret, StringComparison.Ordinal) && hostile.SystemdStatus == "unavailable", "Control rechecks structured fields at its own output boundary.");
        failTerminal = false;
        client.Hostile = false;
        NodeResource original = node;
        foreach (NodeResource changed in new[] { original with { Id = "replacement-node" }, original with { AgentId = "replacement-agent" }, original with { Enabled = false } })
        {
            client.BeforeRead = () => node = changed;
            AdminServiceResult<HostDiagnosticsResponse> stale = await service.GetAsync("node-a", null, null, _admin, "trace", default);
            Assert(stale.ErrorResult is { StatusCode: 409 } && stale.Data is null && audit.Last().Outcome == "failed", "Discard diagnostics when the node is replaced, rebound or disabled during the RPC.");
            node = original;
        }

        client.BeforeRead = null;
        node = node with { Enabled = false };
        Assert((await service.GetAsync("node-a", null, null, _admin, "trace", default)).ErrorResult is { StatusCode: 404 }, "Disabled nodes cannot be diagnosed.");
    }

    private static async Task VerifyStreamBoundsAsync()
    {
        Type runner = typeof(AgentDiagnostics).Assembly.GetType("Cluster.Services.HostDiagnosticsProcessRunner")!;
        MethodInfo read = runner.GetMethod("ReadOutputAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        MethodInfo error = runner.GetMethod("DrainErrorAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task<string> Read(string output, int limit)
        {
            return (Task<string>)read.Invoke(null, [new MemoryStream(System.Text.Encoding.UTF8.GetBytes(output)), limit, CancellationToken.None])!;
        }

        string boundary = new string('x', 1024) + "\n";
        Assert(await Read(boundary, 2048) == boundary, "Exactly 1024 bytes per line are accepted.");
        await ExpectAsync<InvalidDataException>(() => Read(new string('x', 1025), 2048));
        await ExpectAsync<InvalidDataException>(() => Read(string.Concat(Enumerable.Repeat(boundary, 57)), 56 * 1024));
        Task<bool> excessiveError = (Task<bool>)error.Invoke(null, [new MemoryStream(new byte[1025]), CancellationToken.None])!;
        await ExpectAsync<InvalidDataException>(() => excessiveError);
    }

    private static async Task VerifyOwnedProcessTreeAsync()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            Console.WriteLine("SKIP host diagnostics process cleanup: Windows/Linux fixture required");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "kvm-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string identities = Path.Combine(directory, "owned-pids");
        int[] owned = [];
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        Task<AgentCommandResult>? pending = null;
        try
        {
            ProcessStartInfo start = new() { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (OperatingSystem.IsWindows())
            {
                start.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                start.ArgumentList.Add("-NoProfile");
                start.ArgumentList.Add("-NonInteractive");
                start.ArgumentList.Add("-Command");
                start.ArgumentList.Add("$child = Start-Process -FilePath $PSHOME/powershell.exe -ArgumentList @('-NoProfile','-NonInteractive','-Command','Start-Sleep -Seconds 30') -WindowStyle Hidden -PassThru; [IO.File]::WriteAllText('"
                    + identities.Replace("'", "''", StringComparison.Ordinal) + "', $PID.ToString() + ',' + $child.Id.ToString()); Start-Sleep -Seconds 30");
            }
            else
            {
                start.FileName = "/bin/sh";
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("sleep 30 & child=$!; printf '%s,%s' \"$$\" \"$child\" > '" + identities.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'; wait");
            }

            MethodInfo run = typeof(AgentDiagnostics).Assembly.GetType("Cluster.Services.HostDiagnosticsProcessRunner")!.GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            pending = (Task<AgentCommandResult>)run.Invoke(null, [start, cancellation.Token])!;
            Stopwatch ready = Stopwatch.StartNew();
            while (owned.Length != 2 && ready.Elapsed < TimeSpan.FromSeconds(5))
            {
                try
                {
                    if (File.Exists(identities))
                    {
                        string[] values = (await File.ReadAllTextAsync(identities)).Split(',');
                        if (values.Length == 2 && values.All(value => int.TryParse(value, out _)))
                        {
                            owned = values.Select(value => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                        }
                    }
                }
                catch (IOException)
                {
                    // The child may still be committing the small readiness record.
                }

                await Task.Delay(25);
            }

            Assert(owned.Length == 2 && owned.All(IsRunning), "The fixture must create both an owned root and child.");
            cancellation.Cancel();
            await ExpectAsync<OperationCanceledException>(() => pending);
            Assert(owned.All(pid => !IsRunning(pid)), "Cancellation must terminate the owned process tree.");
        }
        finally
        {
            cancellation.Cancel();
            if (pending is not null)
            {
                try
                {
                    await pending;
                }
                catch (OperationCanceledException)
                {
                }
            }

            foreach (int pid in owned.Where(IsRunning))
            {
                try
                {
                    using Process process = Process.GetProcessById(pid);
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }

            File.Delete(identities);
            Directory.Delete(directory);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static AgentCommandResult Success(ProcessStartInfo start, string journal)
    {
        return start.FileName.EndsWith("systemctl", StringComparison.Ordinal)
            ? new(0, $"Id={start.ArgumentList[^1]}\nLoadState=loaded\nActiveState=active\nSubState=running\n") : new(0, journal);
    }

    private static string Journal(DateTimeOffset? timestamp = null)
    {
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["__REALTIME_TIMESTAMP"] = ((timestamp ?? DateTimeOffset.UtcNow.AddSeconds(-2)).ToUnixTimeMilliseconds() * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["_SYSTEMD_UNIT"] = "libvirtd.service",
            ["PRIORITY"] = "3",
            ["MESSAGE"] = _secret + " https://user:password@host/ Authorization: Bearer token ssh-rsa AAAA -----BEGIN OPENSSH PRIVATE KEY-----",
            ["_CMDLINE"] = "password=" + _secret,
        });
    }

    private static async Task ExpectAsync<TException>(Func<Task> action)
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

        throw new InvalidOperationException("Expected " + typeof(TException).Name);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FixtureFactory(FixtureClient client) : IClusterClientFactory
    {
        public (string Node, string Id, string? Agent) Identity { get; private set; }

        public bool TryCreate(string node, out ClusterAgent.ClusterAgentClient? result)
        {
            throw new InvalidOperationException("Diagnostics must use the identity-sensitive factory overload.");
        }

        public bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out ClusterAgent.ClusterAgentClient? result)
        {
            Identity = (node, expectedNodeId, expectedAgentId);
            result = client;
            return true;
        }
    }

    private sealed class FixtureClient : ClusterAgent.ClusterAgentClient
    {
        public int Calls { get; private set; }

        public bool Hostile { get; set; }

        public Action? BeforeRead { get; set; }

        public Exception? Failure { get; set; }

        public override AsyncUnaryCall<HostDiagnosticsReply> GetHostDiagnosticsAsync(HostDiagnosticsRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            BeforeRead?.Invoke();
            Assert(deadline > DateTime.UtcNow && deadline <= DateTime.UtcNow.AddSeconds(11) && headers?.GetValue("x-kvmcontrol-request-id") == "trace", "Propagate a bounded deadline and audit correlation.");
            HostDiagnosticsReply reply = new()
            {
                ObservedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Minutes = request.Minutes,
                Lines = request.Lines,
                SystemdStatus = "available",
                JournalStatus = "available",
            };
            reply.Units.AddRange(_units.Select(unit => new HostDiagnosticsUnit { Unit = unit, Availability = Hostile ? _secret : "available", LoadState = "loaded", ActiveState = Hostile ? _secret : "active", SubState = "running" }));
            Task<HostDiagnosticsReply> result = Failure is null ? Task.FromResult(reply) : Task.FromException<HostDiagnosticsReply>(Failure);
            return new AsyncUnaryCall<HostDiagnosticsReply>(result, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }
    }
}

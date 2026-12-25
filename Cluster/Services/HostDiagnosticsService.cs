using Kvm.Protos;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cluster.Services;

// Singleton. Neither commands nor journal text are accepted from callers.
public sealed class HostDiagnosticsService(
    Func<ProcessStartInfo, CancellationToken, Task<HostDiagnosticsCommandResult>>? runner = null,
    TimeSpan? commandTimeout = null)
{
    private static readonly string[] _units = ["libvirtd.service", "virtqemud.service", "virtnetworkd.service", "websockify.service"];
    private readonly TimeSpan _commandTimeout = commandTimeout ?? TimeSpan.FromSeconds(3);
    private readonly SemaphoreSlim _collections = new(2, 2);

    public async Task<HostDiagnosticsReply> ReadAsync(int? minutes, int? lines, CancellationToken cancellationToken)
    {
        int window = minutes ?? 15;
        int limit = lines ?? 100;
        ArgumentOutOfRangeException.ThrowIfLessThan(window, 1, nameof(minutes));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(window, 60, nameof(minutes));
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1, nameof(lines));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 200, nameof(lines));
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource collection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        collection.CancelAfter(TimeSpan.FromSeconds(8));
        await _collections.WaitAsync(collection.Token);
        try
        {
            DateTimeOffset until = DateTimeOffset.UtcNow;
            DateTimeOffset since = until.AddMinutes(-window);
            Task<CommandObservation>[] unitTasks = _units.Select(unit => ObserveAsync(SystemdCommand(unit), HostDiagnosticsProcessRunner.UnitOutputBytes, collection.Token, cancellationToken)).ToArray();
            Task<CommandObservation> journalTask = ObserveAsync(JournalCommand(since, until, limit), HostDiagnosticsProcessRunner.JournalOutputBytes, collection.Token, cancellationToken);
            CommandObservation[] observations = await Task.WhenAll(unitTasks.Append(journalTask));
            CommandObservation journal = observations[^1];
            cancellationToken.ThrowIfCancellationRequested();
            HostDiagnosticsReply reply = new()
            {
                ObservedAtUnixMs = until.ToUnixTimeMilliseconds(),
                Minutes = window,
                Lines = limit,
                JournalStatus = journal.Status,
                Truncated = observations.Any(item => item.Truncated),
            };
            for (int index = 0; index < _units.Length; index++)
            {
                reply.Units.Add(ParseUnit(_units[index], observations[index]));
            }

            reply.SystemdStatus = reply.Units.Any(unit => unit.Availability == "timedOut") ? "timedOut"
                : reply.Units.Any(unit => unit.Availability == "unavailable") ? "unavailable" : "available";
            if (journal.Status == "available")
            {
                ParseJournal(journal.Output, since, until, limit, reply);
            }

            return reply;
        }
        finally
        {
            _collections.Release();
        }
    }

    private static ProcessStartInfo SystemdCommand(string unit)
    {
        ProcessStartInfo start = Start("/usr/bin/systemctl");
        foreach (string argument in new[] { "show", "--no-pager", "--all", "--property=Id,LoadState,ActiveState,SubState", "--", unit })
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static ProcessStartInfo JournalCommand(DateTimeOffset since, DateTimeOffset until, int limit)
    {
        ProcessStartInfo start = Start("/usr/bin/journalctl");
        foreach (string argument in new[]
        {
            "--no-pager", "--output=json", "--output-fields=__REALTIME_TIMESTAMP,_SYSTEMD_UNIT,PRIORITY",
            "--since", "@" + since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            "--until", "@" + until.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            "--lines", limit.ToString(CultureInfo.InvariantCulture),
        })
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string unit in _units)
        {
            start.ArgumentList.Add("--unit=" + unit);
        }

        return start;
    }

    private static ProcessStartInfo Start(string executable)
    {
        ProcessStartInfo start = new(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.Environment.Clear();
        start.Environment["LANG"] = "C";
        start.Environment["LC_ALL"] = "C";
        start.Environment["SYSTEMD_PAGER"] = "cat";
        start.Environment["SYSTEMD_COLORS"] = "0";
        return start;
    }

    private async Task<CommandObservation> ObserveAsync(ProcessStartInfo start, int byteLimit, CancellationToken deadline, CancellationToken caller)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        timeout.CancelAfter(_commandTimeout);
        try
        {
            // The runner observes cancellation and completes owned-process cleanup before returning.
            HostDiagnosticsCommandResult result = await (runner ?? HostDiagnosticsProcessRunner.RunAsync)(start, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (Encoding.UTF8.GetByteCount(result.StandardOutput) > byteLimit
                || result.StandardOutput.Split('\n').Any(line => Encoding.UTF8.GetByteCount(line) > HostDiagnosticsProcessRunner.MaximumLineBytes))
            {
                return new("unavailable", string.Empty, true);
            }

            return result.ExitCode == 0 && !result.HasStandardError
                ? new("available", result.StandardOutput) : new("unavailable", string.Empty);
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested)
        {
            return new("timedOut", string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            return new("unavailable", string.Empty, true);
        }
        catch (Exception)
        {
            // Tool errors and both streams can contain credentials. Never log or forward them.
            return new("unavailable", string.Empty);
        }
    }

    private static HostDiagnosticsUnit ParseUnit(string unit, CommandObservation observation)
    {
        HostDiagnosticsUnit result = new() { Unit = unit, Availability = observation.Status == "available" ? "unavailable" : observation.Status, LoadState = "unknown", ActiveState = "unknown", SubState = "unknown" };
        if (observation.Status != "available")
        {
            return result;
        }

        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        foreach (string line in observation.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = line.IndexOf('=');
            if (separator < 1 || !fields.TryAdd(line[..separator], line[(separator + 1)..].TrimEnd('\r')))
            {
                return result;
            }
        }

        if (fields.Count != 4 || fields.GetValueOrDefault("Id") != unit
            || !fields.TryGetValue("LoadState", out string? load) || !fields.TryGetValue("ActiveState", out string? active) || !fields.TryGetValue("SubState", out string? sub))
        {
            return result;
        }

        result.LoadState = load is "loaded" or "not-found" or "masked" or "error" or "bad-setting" or "stub" or "merged" ? load : "unknown";
        result.ActiveState = active is "active" or "inactive" or "failed" or "activating" or "deactivating" or "reloading" or "maintenance" or "refreshing" ? active : "unknown";
        result.SubState = sub is "running" or "dead" or "failed" or "exited" or "start" or "start-pre" or "start-post" or "stop" or "stop-sigterm" or "stop-sigkill" or "stop-post" or "auto-restart" or "condition" or "reload" ? sub : "unknown";
        result.Availability = load == "not-found" ? "notFound"
            : result.LoadState == "unknown" || result.ActiveState == "unknown" || result.SubState == "unknown" ? "unavailable" : "available";
        return result;
    }

    private static void ParseJournal(string output, DateTimeOffset since, DateTimeOffset until, int limit, HostDiagnosticsReply reply)
    {
        string[] rows = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        reply.Truncated |= rows.Length >= limit;
        if (rows.Length > limit)
        {
            reply.JournalStatus = "unavailable";
            return;
        }

        try
        {
            foreach (string row in rows)
            {
                using JsonDocument document = JsonDocument.Parse(row, new JsonDocumentOptions { MaxDepth = 4 });
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("_SYSTEMD_UNIT", out JsonElement unit) || unit.ValueKind != JsonValueKind.String
                    || !_units.Contains(unit.GetString(), StringComparer.Ordinal) || !root.TryGetProperty("__REALTIME_TIMESTAMP", out JsonElement time)
                    || time.ValueKind != JsonValueKind.String || !long.TryParse(time.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long micros)
                    || micros / 1000 < since.ToUnixTimeMilliseconds() || micros / 1000 > until.ToUnixTimeMilliseconds())
                {
                    reply.Truncated = true;
                    continue;
                }

                HostDiagnosticsJournalEntry entry = new() { Unit = unit.GetString()!, TimestampUnixMs = micros / 1000, Category = "unknown" };
                if (root.TryGetProperty("PRIORITY", out JsonElement priority) && priority.ValueKind == JsonValueKind.String
                    && int.TryParse(priority.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value is >= 0 and <= 7)
                {
                    entry.Priority = value;
                    entry.Category = value switch { <= 2 => "critical", 3 => "error", 4 => "warning", 5 => "notice", 6 => "info", _ => "debug" };
                }

                // MESSAGE, command lines, identities, cursors and all other fields are discarded.
                reply.Journal.Add(entry);
            }
        }
        catch (JsonException)
        {
            reply.Journal.Clear();
            reply.JournalStatus = "unavailable";
        }
    }

    private sealed record CommandObservation(string Status, string Output, bool Truncated = false);
}

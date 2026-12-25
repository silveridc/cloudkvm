using Control.Interface;
using Control.Model;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Text.Json;

namespace Control.Services;

// Scoped. Start auditing commits before any diagnostics RPC is allowed.
public sealed class HostDiagnosticsService(
    ResourceStore resources,
    IClusterClientFactory clients,
    AuditWriter audits,
    ILogger<HostDiagnosticsService> logger,
    Func<string, CancellationToken, Task<NodeResource>>? resolveNode = null,
    Func<AuditEntry, CancellationToken, Task>? writeAudit = null)
{
    private static readonly string[] _units = ["libvirtd.service", "virtqemud.service", "virtnetworkd.service", "websockify.service"];

    public async Task<AdminServiceResult<HostDiagnosticsResponse>> GetAsync(string node, int? minutes, int? lines, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        if (!actor.IsSuperAdministrator || !actor.Can("inventory.read", node))
        {
            return AdminServiceResult<HostDiagnosticsResponse>.Fail("Permission denied.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        }

        int window = minutes ?? 15;
        int limit = lines ?? 100;
        if (window is < 1 or > 60)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.ValidationError("minutes", "Minutes must be between 1 and 60.");
        }

        if (limit is < 1 or > 200)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.ValidationError("lines", "Lines must be between 1 and 200.");
        }

        NodeResource current;
        try
        {
            current = await (resolveNode ?? resources.GetNodeIdentityAsync)(node, cancellationToken);
        }
        catch (ResourceException exception)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.ResourceError(exception);
        }

        if (!current.Enabled || !current.RpcTokenConfigured
            || !clients.TryCreate(current.Name, current.Id, current.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.NotFound();
        }

        AuditEntry entry = new(
            actor.Id,
            actor.UserName,
            "host.diagnostics.read",
            current.Id,
            "started",
            current.Name,
            CorrelationId: OperationAuditMetadata.Correlation(correlation),
            Changes: JsonSerializer.Serialize(new { minutes = window, lines = limit }));
        try
        {
            await WriteAsync(entry, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogError("Unable to record host diagnostics audit start; no host read was performed.");
            return AdminServiceResult<HostDiagnosticsResponse>.Fail("Audit storage is unavailable.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable);
        }

        string outcome = "failed";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            HostDiagnosticsReply reply = await client.GetHostDiagnosticsAsync(
                new HostDiagnosticsRequest { Minutes = window, Lines = limit },
                headers: new Metadata { { "x-kvmcontrol-request-id", entry.CorrelationId! } },
                deadline: DateTime.UtcNow.AddSeconds(10),
                cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            NodeResource latest;
            try
            {
                latest = await (resolveNode ?? resources.GetNodeIdentityAsync)(current.Name, cancellationToken);
            }
            catch (ResourceException exception) when (exception.StatusCode == StatusCodes.Status404NotFound)
            {
                return IdentityChanged();
            }

            if (!latest.Enabled || latest.Id != current.Id || latest.AgentId != current.AgentId)
            {
                return IdentityChanged();
            }

            HostDiagnosticsResponse response = ToResponse(current.Name, window, limit, reply);
            outcome = response.SystemdStatus == "available" && response.JournalStatus == "available" ? "succeeded" : "partial";
            return AdminServiceResult<HostDiagnosticsResponse>.Ok(response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        catch (RpcException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw new OperationCanceledException(cancellationToken);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.ClusterError(exception);
        }
        catch (InvalidDataException)
        {
            return AdminServiceResult<HostDiagnosticsResponse>.ClusterError(new RpcException(new Status(StatusCode.DataLoss, "Invalid diagnostics response.")));
        }
        finally
        {
            try
            {
                using CancellationTokenSource completion = new(TimeSpan.FromSeconds(3));
                await WriteAsync(entry with { Outcome = outcome }, completion.Token);
            }
            catch (Exception)
            {
                // Reading already completed; preserve its result and never log a reply or exception body.
                logger.LogError("Unable to record host diagnostics audit completion; the result remains {Outcome}.", outcome);
            }
        }
    }

    private Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        return (writeAudit ?? audits.WriteAsync)(entry, cancellationToken);
    }

    private static AdminServiceResult<HostDiagnosticsResponse> IdentityChanged()
    {
        return AdminServiceResult<HostDiagnosticsResponse>.Fail("The node identity changed; reload and retry diagnostics.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }

    private static HostDiagnosticsResponse ToResponse(string node, int minutes, int lines, HostDiagnosticsReply reply)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (reply.Minutes != minutes || reply.Lines != lines || reply.ObservedAtUnixMs < now - 60_000 || reply.ObservedAtUnixMs > now + 60_000
            || reply.Units.Count != _units.Length || reply.Journal.Count > lines
            || reply.Units.Select(unit => unit.Unit).Distinct(StringComparer.Ordinal).Count() != _units.Length)
        {
            throw new InvalidDataException();
        }

        HostDiagnosticsUnitResponse[] units = reply.Units.Select(unit =>
        {
            if (!_units.Contains(unit.Unit, StringComparer.Ordinal))
            {
                throw new InvalidDataException();
            }

            string load = unit.LoadState is "loaded" or "not-found" or "masked" or "error" or "bad-setting" or "stub" or "merged" ? unit.LoadState : "unknown";
            string active = unit.ActiveState is "active" or "inactive" or "failed" or "activating" or "deactivating" or "reloading" or "maintenance" or "refreshing" ? unit.ActiveState : "unknown";
            string sub = unit.SubState is "running" or "dead" or "failed" or "exited" or "start" or "start-pre" or "start-post" or "stop" or "stop-sigterm" or "stop-sigkill" or "stop-post" or "auto-restart" or "condition" or "reload" ? unit.SubState : "unknown";
            string availability = unit.Availability is "available" or "unavailable" or "timedOut" or "notFound" ? unit.Availability : "unavailable";
            if (availability == "available" && (load == "unknown" || active == "unknown" || sub == "unknown"))
            {
                availability = "unavailable";
            }

            return new HostDiagnosticsUnitResponse(unit.Unit, availability, load, active, sub);
        }).ToArray();
        HostDiagnosticsJournalEntryResponse[] journal = reply.Journal.Select(item =>
        {
            if (!_units.Contains(item.Unit, StringComparer.Ordinal)
                || item.TimestampUnixMs < reply.ObservedAtUnixMs - (minutes * 60_000L) || item.TimestampUnixMs > reply.ObservedAtUnixMs)
            {
                throw new InvalidDataException();
            }

            return new HostDiagnosticsJournalEntryResponse(
                DateTimeOffset.FromUnixTimeMilliseconds(item.TimestampUnixMs),
                item.Unit,
                item.HasPriority && item.Priority is >= 0 and <= 7 ? item.Priority : null,
                item.Category is "critical" or "error" or "warning" or "notice" or "info" or "debug" ? item.Category : "unknown");
        }).ToArray();
        string systemd = units.Any(unit => unit.Availability == "timedOut") ? "timedOut"
            : units.Any(unit => unit.Availability == "unavailable") ? "unavailable" : Status(reply.SystemdStatus);
        return new HostDiagnosticsResponse(node, DateTimeOffset.FromUnixTimeMilliseconds(reply.ObservedAtUnixMs), minutes, lines, systemd, Status(reply.JournalStatus), reply.Truncated, units, journal);
    }

    private static string Status(string value)
    {
        return value is "available" or "timedOut" ? value : "unavailable";
    }
}

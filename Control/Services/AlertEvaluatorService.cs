using Control.Data.Entity;
using Control.Resources;
using System.Net;

namespace Control.Services;

// Evaluates threshold alert rules against live MetricsStore snapshots and dispatches sanitized webhook notices.
public sealed class AlertEvaluatorService(
    IServiceScopeFactory scopeFactory,
    MetricsStore metricsStore,
    INodeRegistry nodeRegistry,
    ILogger<AlertEvaluatorService> logger) : BackgroundService
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMinutes(1);
    private static readonly HttpClient _webhookClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_pollInterval, stoppingToken);
                await EvaluateAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Alert evaluation cycle failed.");
            }
        }
    }

    public static bool EvaluateCondition(string metric, double observed, double threshold)
    {
        return metric switch
        {
            "cpu" or "memory" or "disk" => observed >= threshold,
            "offline" => observed >= 1.0,
            _ => false,
        };
    }

    public static bool IsSafeWebhookUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (uri.Scheme is not ("https" or "http"))
        {
            return false;
        }

        if (IPAddress.TryParse(uri.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip))
        {
            return false;
        }

        return !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        Phase7Store store = scope.ServiceProvider.GetRequiredService<Phase7Store>();
        IReadOnlyList<AlertRuleRow> rules = await store.ListAlertRulesAsync(cancellationToken);
        DateTime now = DateTime.UtcNow;

        foreach (AlertRuleRow rule in rules.Where(item => item.Enabled))
        {
            foreach (NodeConnection node in nodeRegistry.GetNodes())
            {
                if (!string.IsNullOrWhiteSpace(rule.NodeFilter) && !string.Equals(rule.NodeFilter, node.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                NodeMetricsEntry? entry = metricsStore.TryGet(node.Name);
                double? observed = ExtractMetric(rule.Metric, entry, now);
                if (observed is null)
                {
                    continue;
                }

                bool firing = EvaluateCondition(rule.Metric, observed.Value, rule.Threshold);
                AlertEventRow? existing = await store.GetOpenAlertAsync(rule.Id, node.Name, cancellationToken);
                if (firing && existing is null)
                {
                    AlertEventRow created = await store.AddAlertEventAsync(
                        new AlertEventRow
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            RuleId = rule.Id,
                            RuleName = rule.Name,
                            NodeName = node.Name,
                            Metric = rule.Metric,
                            ObservedValue = observed.Value,
                            Threshold = rule.Threshold,
                            State = "firing",
                            TriggeredAt = now,
                        },
                        cancellationToken);
                    await SendWebhookBestEffortAsync(rule, created, cancellationToken);
                }
                else if (!firing && existing is not null)
                {
                    await store.ResolveAlertEventAsync(existing.Id, now, cancellationToken);
                }
            }
        }
    }

    private static double? ExtractMetric(string metric, NodeMetricsEntry? entry, DateTime nowUtc)
    {
        if (metric == "offline")
        {
            bool offline = entry?.LastSeenUtc is null || (nowUtc - entry.LastSeenUtc.Value.UtcDateTime) > TimeSpan.FromMinutes(2);
            return offline ? 1.0 : 0.0;
        }

        if (entry?.Snapshot?.Host is not { } host)
        {
            return null;
        }

        return metric switch
        {
            "cpu" => host.HasCpuUsageRatio ? Math.Round(host.CpuUsageRatio * 100.0, 2) : null,
            "memory" => host.HasMemoryTotalBytes && host.HasMemoryAvailableBytes && host.MemoryTotalBytes > 0
                ? Math.Round((1.0 - ((double)host.MemoryAvailableBytes / host.MemoryTotalBytes)) * 100.0, 2)
                : null,
            "disk" => host.HasDiskTotalBytes && host.HasDiskAvailableBytes && host.DiskTotalBytes > 0
                ? Math.Round((1.0 - ((double)host.DiskAvailableBytes / host.DiskTotalBytes)) * 100.0, 2)
                : null,
            _ => null,
        };
    }

    private async Task SendWebhookBestEffortAsync(AlertRuleRow rule, AlertEventRow alert, CancellationToken cancellationToken)
    {
        if (!IsSafeWebhookUrl(rule.WebhookUrl))
        {
            return;
        }

        try
        {
            using HttpResponseMessage response = await _webhookClient.PostAsJsonAsync(
                rule.WebhookUrl,
                new { rule = rule.Name, node = alert.NodeName, metric = alert.Metric, value = alert.ObservedValue, threshold = alert.Threshold, state = alert.State, at = alert.TriggeredAt },
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Webhook notification failed for alert rule {RuleName}.", rule.Name);
        }
    }
}

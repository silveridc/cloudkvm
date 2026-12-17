using Control.Data.Context;
using Control.Data.Entity;
using Kvm.Protos;
using Microsoft.EntityFrameworkCore;

namespace Control.Services;

// Singleton. Every write is a complete sample, never a sum of polls or a mixture of different boots.
public sealed class MetricsHistoryStore(ControlDatabase database)
{
    private const int _retentionHours = 168;
    private const int _deleteBatchSize = 4096;

    public static bool IsSupportedWindow(int hours)
    {
        return hours is 1 or 24 or _retentionHours;
    }

    public Task RecordAsync(string nodeId, NodeMetricsReply reply, DateTimeOffset now, CancellationToken cancellationToken)
    {
        NodeMetricsEntry entry = new(now, reply, null) { NodeId = nodeId, ByUuid = ClusterMetricsAggregator.IndexByUuid(reply) };
        return RecordAsync(entry, cancellationToken);
    }

    internal async Task RecordAsync(NodeMetricsEntry entry, CancellationToken cancellationToken)
    {
        if (entry.NodeId is not string nodeId || entry.LastSeenUtc is not DateTimeOffset now || entry.LastError is not null
            || entry.Snapshot is not { HasSampledAtUnixMs: true } reply || entry.ByUuid is not { Count: > 0 } index
            || reply.SampledAtUnixMs < now.AddHours(-_retentionHours).ToUnixTimeMilliseconds() || reply.SampledAtUnixMs > now.AddMinutes(1).ToUnixTimeMilliseconds())
        {
            return;
        }

        DateTime sampledAt = DateTimeOffset.FromUnixTimeMilliseconds(reply.SampledAtUnixMs).UtcDateTime;
        DateTime minute = Minute(sampledAt);
        List<VmMetricsMinuteRow> samples = new(index.Count);
        foreach ((Guid uuid, VirtualMachineMetrics metrics) in index)
        {
            ClusterVirtualMachineMetricsResponse values = ClusterMetricsAggregator.ToResponse(metrics);
            samples.Add(new VmMetricsMinuteRow
            {
                NodeId = nodeId,
                VmUuid = uuid.ToString("D"),
                MinuteUtc = minute,
                SampledAtUtc = sampledAt,
                CpuUsageRatio = values.CpuUsageRatio,
                MemoryUsedBytes = values.MemoryUsedBytes,
                RxBytesPerSecond = values.RxBytesPerSecond,
                TxBytesPerSecond = values.TxBytesPerSecond,
                ReadBytesPerSecond = values.ReadBytesPerSecond,
                WriteBytesPerSecond = values.WriteBytesPerSecond,
                ReadIops = values.ReadIops,
                WriteIops = values.WriteIops,
            });
        }

        // One read per node, not per VM. A competing insert or timestamp update invalidates the batch.
        for (int attempt = 0; ; attempt++)
        {
            await using ControlDbContext context = database.CreateContext();
            Dictionary<string, VmMetricsMinuteRow> existing = await context.VmMetricsMinutes
                .Where(row => row.MinuteUtc == minute && row.NodeId == nodeId)
                .ToDictionaryAsync(row => row.VmUuid, cancellationToken);
            foreach (VmMetricsMinuteRow sample in samples)
            {
                if (!existing.TryGetValue(sample.VmUuid, out VmMetricsMinuteRow? row))
                {
                    context.VmMetricsMinutes.Add(sample);
                }
                else if (row.SampledAtUtc < sampledAt)
                {
                    context.Entry(row).CurrentValues.SetValues(sample);
                }
            }

            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException exception) when (attempt < 2 && (exception is DbUpdateConcurrencyException || ControlDatabase.IsUniqueViolation(exception)))
            {
                // Reread the winning timestamp in a fresh context, including after a Control restart.
            }
        }
    }

    public async Task<MetricsHistoryResponse> ReadAsync(string nodeId, Guid uuid, int hours, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!IsSupportedWindow(hours))
        {
            throw new ArgumentOutOfRangeException(nameof(hours));
        }

        string vmUuid = uuid.ToString("D");
        DateTime end = Minute(now.UtcDateTime);
        DateTime start = end.AddHours(-hours);
        await using ControlDbContext context = database.CreateContext();
        List<MetricsHistoryPoint> points = await context.VmMetricsMinutes.AsNoTracking()
            .Where(row => row.NodeId == nodeId && row.VmUuid == vmUuid && row.MinuteUtc > start && row.MinuteUtc <= end)
            .OrderBy(row => row.MinuteUtc)
            .Take(hours * 60)
            .Select(row => new MetricsHistoryPoint(
                new DateTimeOffset(row.MinuteUtc, TimeSpan.Zero),
                row.CpuUsageRatio,
                row.MemoryUsedBytes,
                row.RxBytesPerSecond,
                row.TxBytesPerSecond,
                row.ReadBytesPerSecond,
                row.WriteBytesPerSecond,
                row.ReadIops,
                row.WriteIops))
            .ToListAsync(cancellationToken);
        return new MetricsHistoryResponse(points);
    }

    public async Task<bool> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTime cutoff = Minute(now.UtcDateTime).AddHours(-_retentionHours);
        await using ControlDbContext context = database.CreateContext();

        // Sweep whole minutes in index order, including any ties at the batch boundary.
        List<DateTime> expired = await context.VmMetricsMinutes.AsNoTracking()
            .Where(row => row.MinuteUtc <= cutoff)
            .OrderBy(row => row.MinuteUtc)
            .Select(row => row.MinuteUtc)
            .Take(_deleteBatchSize)
            .ToListAsync(cancellationToken);
        if (expired.Count > 0)
        {
            DateTime through = expired[^1];
            await context.VmMetricsMinutes.Where(row => row.MinuteUtc <= through).ExecuteDeleteAsync(cancellationToken);
        }

        return expired.Count == _deleteBatchSize;
    }

    private static DateTime Minute(DateTime utc)
    {
        return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);
    }
}

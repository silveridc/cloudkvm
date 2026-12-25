using Control.Data.Entity;
using Control.Model.Options;
using Microsoft.Extensions.DependencyInjection;

namespace Control.Services;

// Auto-purge runs only when RecycleBin:AutoPurgeEnabled is explicitly configured to true.
public sealed class RecycleBinCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<RecycleBinOptions> options,
    ILogger<RecycleBinCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            RecycleBinOptions current = options.CurrentValue;
            int intervalMinutes = Math.Clamp(current.SweepIntervalMinutes, 5, 1440);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!options.CurrentValue.AutoPurgeEnabled)
            {
                continue;
            }

            try
            {
                using IServiceScope scope = scopeFactory.CreateScope();
                VmRecycleBinStore store = scope.ServiceProvider.GetRequiredService<VmRecycleBinStore>();
                VmLifecycleService lifecycle = scope.ServiceProvider.GetRequiredService<VmLifecycleService>();
                IReadOnlyList<VmRecycleBinRow> expired = await store.ListExpiredAsync(DateTime.UtcNow, 20, stoppingToken);
                foreach (VmRecycleBinRow row in expired)
                {
                    try
                    {
                        await lifecycle.ExecutePurgeAsync(row, deleteStorage: true, stoppingToken);
                        logger.LogInformation("Auto-purged expired recycled VM {VmName} ({DeleteId}) on {NodeName}.", row.VmName, row.Id, row.NodeName);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogWarning(exception, "Failed to auto-purge recycled VM {VmName} ({DeleteId}) on {NodeName}.", row.VmName, row.Id, row.NodeName);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Recycle bin cleanup sweep failed.");
            }
        }
    }
}

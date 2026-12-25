using Cluster.Interface;

namespace Cluster.Services;

public sealed class VncConsoleCleanupService(IVncConsoleService vncConsoleService) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await vncConsoleService.CleanupExpiredSessionsAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await vncConsoleService.CleanupExpiredSessionsAsync(CancellationToken.None);
        }
    }
}

using Control.Model;
using Grpc.Core;

namespace Control.Services;

public sealed class OperationWorker(
    OperationQueue operationQueue,
    IOptions<Model.Options.OperationOptions> options,
    ILogger<OperationWorker> logger) : BackgroundService
{
    private readonly int _workerCount = Math.Clamp(options.Value.WorkerCount, 1, 64);
    private readonly TimeSpan _executionTimeout = TimeSpan.FromMinutes(Math.Clamp(options.Value.ExecutionTimeoutMinutes, 1, 1440));

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.WhenAll(Enumerable.Range(0, _workerCount).Select(_ => RunWorkerAsync(stoppingToken)).Append(ObserveCancellationsAsync(stoppingToken)));
    }

    private async Task ObserveCancellationsAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await operationQueue.ObserveCancellationsAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Unable to observe remote operation cancellations.");
            }
        }
    }

    private async Task RunWorkerAsync(CancellationToken stoppingToken)
    {
        await foreach (OperationWorkItem item in operationQueue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ExecuteOperationAsync(item, stoppingToken);
            }
            catch (Exception exception)
            {
                logger.LogCritical(exception, "Operation worker failed while processing {OperationId}.", item.Operation.Id);
            }
        }
    }

    private async Task ExecuteOperationAsync(OperationWorkItem item, CancellationToken stoppingToken)
    {
        ControlOperation operation = item.Operation;
        try
        {
            // A cancellation and a start contend on the shared cache, never on a process-local object.
            if (!await operationQueue.TryStartAsync(operation))
            {
                return;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(_executionTimeout);
            await operationQueue.PrepareExecutionAsync(operation, timeout.Token);

            async Task BeginStageAsync(OperationStage stage)
            {
                lock (operation)
                {
                    operation.Stages = [.. operation.Stages, new(stage, DateTimeOffset.UtcNow)];
                }

                // A missed progress write must not interrupt work already dispatched to the host.
                await SaveSafelyAsync(operation);
            }

            await BeginStageAsync(operation.Type == "vm.provision" ? OperationStage.ProvisionCheck : OperationStage.Execute);
            timeout.Token.ThrowIfCancellationRequested();
            object? result = await OperationProgress.RunAsync(item, BeginStageAsync, timeout.Token);
            Complete(operation, result: result);
        }
        catch (RpcException exception)
        {
            logger.LogWarning(exception, "Cluster RPC failed while executing operation {OperationId}.", operation.Id);
            Complete(operation, exception.StatusCode, "The cluster operation could not be completed.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            Complete(operation, StatusCode.Cancelled, "Operation was cancelled because the service is stopping.");
        }
        catch (OperationCanceledException)
        {
            Complete(operation, StatusCode.DeadlineExceeded, $"Operation exceeded the {_executionTimeout.TotalMinutes:0} minute execution limit.");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Operation {OperationId} failed.", operation.Id);
            Complete(operation, StatusCode.Internal, "The operation failed.");
        }
        finally
        {
            if (operation.CompletedAt is not null)
            {
                await SaveSafelyAsync(operation);
            }

            operationQueue.ReleaseQueueSlot(operation);
        }
    }

    private static void Complete(ControlOperation operation, StatusCode? code = null, string? error = null, object? result = null)
    {
        lock (operation)
        {
            operation.GrpcStatusCode = code?.ToString();
            operation.Error = error;
            operation.Result = result;
            operation.CompletedAt = DateTimeOffset.UtcNow;
            operation.Status = code is null ? OperationStatus.Succeeded : OperationStatus.Failed;
        }

        operation.Completion.TrySetResult();
    }

    private async Task<bool> SaveSafelyAsync(ControlOperation operation)
    {
        try
        {
            await operationQueue.SaveAsync(operation, CancellationToken.None);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to persist operation {OperationId}.", operation.Id);
            return false;
        }
    }
}

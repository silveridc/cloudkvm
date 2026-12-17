using Control.Model;

namespace Control.Services;

// Carry the observer through the existing queued delegate, scoped to this worker and exact intent.
internal sealed class OperationProgress(string intentId, Func<OperationStage, Task> report)
{
    private static readonly AsyncLocal<OperationProgress?> _current = new();
    private readonly string _intentId = intentId;
    private readonly Func<OperationStage, Task> _report = report;

    public static async Task<object?> RunAsync(OperationWorkItem item, Func<OperationStage, Task> observe, CancellationToken cancellationToken)
    {
        if (item.Operation.Type != "vm.provision")
        {
            return await item.Work(cancellationToken);
        }

        _current.Value = new OperationProgress(item.Operation.IdempotencyKey, observe);
        try
        {
            return await item.Work(cancellationToken);
        }
        finally
        {
            _current.Value = null;
        }
    }

    public static Task BeginAsync(string intentId, OperationStage stage)
    {
        OperationProgress? current = _current.Value;
        return current?._intentId == intentId ? current._report(stage) : Task.CompletedTask;
    }
}

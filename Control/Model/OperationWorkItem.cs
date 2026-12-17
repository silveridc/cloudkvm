namespace Control.Model;

public sealed record OperationWorkItem(ControlOperation Operation, Func<CancellationToken, Task<object?>> Work)
{
    public OperationActorMetadata? Actor => Operation.Actor;

    public string? CorrelationId => Operation.CorrelationId;

    public string Target => Operation.Target;
}

namespace Control.Model.Response;

public sealed record OperationResponse(
    string Id,
    string Type,
    string Node,
    OperationStatus Status,
    object? Result,
    string? GrpcStatusCode,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    OperationActorMetadata? Actor = null,
    string? Target = null,
    DateTimeOffset? StartedAt = null)
{
    public string? ProvisioningIntentId { get; init; }

    public IReadOnlyList<OperationStepResponse>? Steps { get; init; }
}

public sealed record OperationStepResponse(
    OperationStage Stage,
    OperationStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    double? DurationMs,
    string? Error);

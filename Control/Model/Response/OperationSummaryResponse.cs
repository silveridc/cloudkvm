namespace Control.Model.Response;

public sealed record OperationSummaryResponse(
    string Id,
    string Type,
    string Node,
    OperationStatus Status,
    string? GrpcStatusCode,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    OperationActorMetadata? Actor = null,
    string? Target = null,
    DateTimeOffset? StartedAt = null)
{
    public string? ProvisioningIntentId { get; init; }
}

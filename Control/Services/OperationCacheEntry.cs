using Control.Model;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Services;

public sealed record OperationCacheEntry(
    string Id,
    string IdempotencyKey,
    string Fingerprint,
    string Type,
    string Node,
    string OwnerId,
    OperationStatus Status,
    JsonElement? Result,
    string? GrpcStatusCode,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    OperationActorMetadata? Actor = null,
    string? CorrelationId = null,
    string? Target = null,
    DateTimeOffset? StartedAt = null,
    IReadOnlyList<OperationStageStart>? Stages = null)
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static OperationCacheEntry From(ControlOperation operation)
    {
        return new OperationCacheEntry(
            operation.Id,
            operation.IdempotencyKey,
            operation.Fingerprint,
            operation.Type,
            operation.Node,
            operation.OwnerId,
            operation.Status,
            operation.Result is null ? null : JsonSerializer.SerializeToElement(operation.Result, _jsonOptions),
            operation.GrpcStatusCode,
            operation.Error,
            operation.CreatedAt,
            operation.CompletedAt,
            operation.Actor,
            operation.CorrelationId,
            operation.Target,
            operation.StartedAt,
            operation.Stages);
    }

    public ControlOperation ToOperation()
    {
        return new ControlOperation(Id, IdempotencyKey, Fingerprint, Type, Node, OwnerId, CreatedAt, Actor, CorrelationId, Target)
        {
            Status = Status,
            Result = Result,
            GrpcStatusCode = GrpcStatusCode,
            Error = Error,
            StartedAt = StartedAt,
            CompletedAt = CompletedAt,
            Stages = Stages ?? [],
        };
    }
}

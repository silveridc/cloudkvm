using Control.Security;

namespace Control.Model;

public sealed record OperationActorMetadata(string Id, string UserName, string DisplayName, string Role)
{
    public static OperationActorMetadata From(AdminActor actor)
    {
        return new(actor.Id, actor.UserName, actor.DisplayName, actor.Role);
    }
}

public sealed class ControlOperation(
    string id,
    string idempotencyKey,
    string fingerprint,
    string type,
    string node,
    string ownerId,
    DateTimeOffset? createdAt = null,
    OperationActorMetadata? actor = null,
    string? correlationId = null,
    string? target = null)
{
    // Deterministic SHA-256 of the normalized node, operation type, and idempotency key.
    public string Id { get; } = id;

    public string IdempotencyKey { get; } = idempotencyKey;

    // A matching scoped key with a different request-body hash is a conflict.
    public string Fingerprint { get; } = fingerprint;

    public string Type { get; } = type;

    // Stored in lowercase.
    public string Node { get; } = node;

    public string OwnerId { get; } = ownerId;

    // This snapshot is immutable and contains no request body or credential material.
    public OperationActorMetadata? Actor { get; } = actor;

    public string? CorrelationId { get; } = correlationId;

    public string Target { get; } = target ?? $"{type}:{node}";

    public Model.Response.OperationStatus Status { get; set; } = Model.Response.OperationStatus.Queued;

    public object? Result { get; set; }

    public string? GrpcStatusCode { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; } = createdAt ?? DateTimeOffset.UtcNow;

    // First transition to Running: worker processing, not proof that a host command started.
    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    // Replace the snapshot at each observed transition. Readers never enumerate a live list.
    public IReadOnlyList<OperationStageStart> Stages { get; internal set; } = [];

    // Signaled on terminal states so callers can await completion.
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

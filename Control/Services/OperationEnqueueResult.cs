namespace Control.Services;

public enum OperationEnqueueResult
{
    Created,

    // Same scoped key and request fingerprint; reuse without executing again.
    Existing,

    // Same scoped key with a different request fingerprint.
    Conflict,

    QueueFull,
}

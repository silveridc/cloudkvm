namespace Control.Model.Response;

public enum OperationStatus
{
    Queued,

    Running,

    Succeeded,

    Failed,

    // Marked by a reader when the owning instance's heartbeat is lost.
    Aborted,

    // Cancelled before a worker atomically claimed execution.
    Cancelled,
}

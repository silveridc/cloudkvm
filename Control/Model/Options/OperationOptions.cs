namespace Control.Model.Options;

public sealed class OperationOptions
{
    public const string SectionName = "Operations";

    // Includes queued and running operations; clamped to 1-4096.
    public int QueueCapacity { get; set; } = 64;

    // Clamped to 1-64 workers.
    public int WorkerCount { get; set; } = 4;

    // Clamped to 1-1440 minutes.
    public int ExecutionTimeoutMinutes { get; set; } = 30;
}

using Control.Model;
using Grpc.Core;

namespace Control.Services;

internal static class OperationTimeline
{
    public static string? Code(ControlOperation operation)
    {
        return Enum.TryParse(operation.GrpcStatusCode, out StatusCode code) && Enum.IsDefined(code) && code.ToString() == operation.GrpcStatusCode
            ? code.ToString()
            : null;
    }

    // Use a closed vocabulary even for older cache entries. Never surface exception details.
    public static string? Error(ControlOperation operation)
    {
        return operation.Status switch
        {
            OperationStatus.Aborted => "Worker heartbeat lost. The host outcome is unknown.",
            OperationStatus.Failed => Code(operation) switch
            {
                nameof(StatusCode.PermissionDenied) => "Permission denied.",
                nameof(StatusCode.FailedPrecondition) => "An operation prerequisite was not met.",
                nameof(StatusCode.Unavailable) => "A required service was unavailable.",
                nameof(StatusCode.DeadlineExceeded) => "The operation timed out. Verify the outcome before taking action.",
                nameof(StatusCode.Cancelled) => "The operation was cancelled.",
                _ => "The operation failed.",
            },
            _ => null,
        };
    }

    public static IReadOnlyList<OperationStepResponse> Steps(ControlOperation operation)
    {
        List<OperationStageStart> starts = [];
        if (operation.StartedAt is not null || operation.Status == OperationStatus.Queued || operation.Stages is [{ Stage: OperationStage.Queue }])
        {
            starts.Add(new(OperationStage.Queue, operation.CreatedAt));
        }

        if (operation.StartedAt is { } workerStart)
        {
            if (operation.Stages.Count == 0)
            {
                starts.Add(new(OperationStage.Worker, workerStart));
            }
            else
            {
                starts.AddRange(operation.Stages);
            }
        }

        List<OperationStepResponse> steps = [];
        for (int index = 0; index < starts.Count; index++)
        {
            OperationStageStart start = starts[index];
            bool last = index == starts.Count - 1;
            OperationStatus status = last ? operation.Status : OperationStatus.Succeeded;

            // Owner loss is an observation, not a measured end time of the interrupted work.
            DateTimeOffset? end = last ? status == OperationStatus.Aborted ? null : operation.CompletedAt : starts[index + 1].StartedAt;
            double? duration = end is { } stop && stop >= start.StartedAt ? (stop - start.StartedAt).TotalMilliseconds : null;
            steps.Add(new OperationStepResponse(start.Stage, status, start.StartedAt, end, duration, last ? Error(operation) : null));
        }

        return steps;
    }
}

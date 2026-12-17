namespace Control.Model;

public enum OperationStage
{
    Queue,
    Prepare,
    Execute,
    ProvisionCheck,
    AgentCheck,
    Dispatch,
    CreateRequest,
    ReadEvidence,
    VerifyAndBind,
    Worker,
}

public sealed record OperationStageStart(OperationStage Stage, DateTimeOffset StartedAt);

using Control.Model;

namespace Control.Services;

internal sealed record OperationStateChange(bool Applied, ControlOperation? Operation);

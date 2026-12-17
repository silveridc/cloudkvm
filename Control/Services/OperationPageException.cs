namespace Control.Services;

public sealed class OperationPageException(string message, bool cursorExpired = false) : Exception(message)
{
    public int HttpStatusCode { get; } = cursorExpired ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
}

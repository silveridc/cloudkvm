using Control.Model;
using Control.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Control.Services;

public sealed class OperationSubmissionService(OperationQueue operationQueue)
{
    public static bool TryValidateIdempotencyKey(string? rawKey, out string idempotencyKey, out string errorMessage)
    {
        idempotencyKey = rawKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(idempotencyKey) || idempotencyKey.Length > 128)
        {
            errorMessage = Resources.Localization.API.invalid_idempotency_key;
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    public async Task<AdminServiceResult<OperationResponse>> EnqueueAsync<TRequest>(
        string type,
        string node,
        TRequest request,
        string? rawIdempotencyKey,
        AdminActor? currentActor,
        string? traceIdentifier,
        string targetName,
        Func<CancellationToken, Task<object?>> work,
        CancellationToken cancellationToken)
    {
        if (!TryValidateIdempotencyKey(rawIdempotencyKey, out string idempotencyKey, out string errorMessage))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("Idempotency-Key", errorMessage);
        }

        string json = JsonSerializer.Serialize(request);
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        OperationActorMetadata? actor = currentActor is null ? null : OperationActorMetadata.From(currentActor);
        string correlationId = OperationAuditMetadata.Correlation(traceIdentifier);
        string target = OperationAuditMetadata.Target(node, targetName);
        OperationReservation reservation = await operationQueue.EnqueueAsync(
            idempotencyKey,
            fingerprint,
            type,
            node,
            work,
            cancellationToken,
            actor,
            correlationId,
            target);
        return reservation.Result switch
        {
            OperationEnqueueResult.Created or OperationEnqueueResult.Existing when reservation.Operation is not null =>
                AdminServiceResult<OperationResponse>.Accepted(reservation.Operation),
            OperationEnqueueResult.Conflict => AdminServiceResult<OperationResponse>.Fail(
                Resources.Localization.API.idempotency_conflict,
                ResponseCode.Conflict,
                StatusCodes.Status409Conflict),
            _ => AdminServiceResult<OperationResponse>.Fail(
                Resources.Localization.API.operation_queue_full,
                ResponseCode.InternalError,
                StatusCodes.Status503ServiceUnavailable),
        };
    }
}

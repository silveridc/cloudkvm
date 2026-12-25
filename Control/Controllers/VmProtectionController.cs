using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class VmProtectionController(VmProtectionService protection) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/snapshots")]
    [ProducesResponseType<Response<IReadOnlyList<VmSnapshotResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSnapshots(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.ListSnapshotsAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/snapshots")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateSnapshot(string node, string name, CreateVmSnapshotRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await protection.CreateSnapshotAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/snapshots/{snapshotName}/revert")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RevertSnapshot(string node, string name, string snapshotName, Model.Requests.VmSnapshotActionRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await protection.RevertSnapshotAsync(node, name, snapshotName, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/snapshots/{snapshotName}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DeleteSnapshot(string node, string name, string snapshotName, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.DeleteSnapshotAsync(node, name, snapshotName, expectedUuid, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/backups")]
    [ProducesResponseType<Response<IReadOnlyList<VmBackupResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBackups(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.ListBackupsAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/backups")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> CreateBackup(string node, string name, CreateVmBackupRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await protection.CreateBackupAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/backups/{backupId}/restore")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RestoreBackup(string node, string name, string backupId, RestoreVmBackupRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await protection.RestoreBackupAsync(node, name, backupId, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/backups/{backupId}")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> DeleteBackup(string node, string name, string backupId, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.DeleteBackupAsync(node, name, backupId, expectedUuid, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/vms/{name}/backuppolicy")]
    [ProducesResponseType<Response<VmBackupPolicyResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBackupPolicy(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.GetBackupPolicyAsync(node, name, expectedUuid, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/backuppolicy")]
    [ProducesResponseType<Response<VmBackupPolicyResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertBackupPolicy(string node, string name, UpsertVmBackupPolicyRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await protection.UpsertBackupPolicyAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/backuppolicy")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteBackupPolicy(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await protection.DeleteBackupPolicyAsync(node, name, expectedUuid, Actor(), Correlation(), cancellationToken));
    }
}

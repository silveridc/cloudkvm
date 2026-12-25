using Control.Model.Requests;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/clusters")]
public sealed class HighAvailabilityController(AdvancedFeatureService service) : AdminControllerBase
{
    [HttpGet("{node}/vms/{name}/migration/preflight")]
    [ProducesResponseType<Response<MigrationPreflightResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreflightMigration(string node, string name, [FromQuery] string? expectedUuid, [FromQuery] string? targetUri, [FromQuery] bool live = true, CancellationToken cancellationToken = default)
    {
        return FromResult(await service.PreflightMigrationAsync(node, name, expectedUuid, targetUri, live, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/migration")]
    [ProducesResponseType<Response<OperationResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Migrate(string node, string name, ExecuteMigrationRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.MigrateAsync(node, name, request, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/ha")]
    [ProducesResponseType<Response<IReadOnlyList<HaPolicyResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListHaPolicies(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListHaPoliciesAsync(node, cancellationToken));
    }

    [HttpPut("{node}/vms/{name}/ha")]
    [ProducesResponseType<Response<HaPolicyResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertHaPolicy(string node, string name, UpsertHaPolicyRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.UpsertHaPolicyAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/vms/{name}/ha")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteHaPolicy(string node, string name, [FromQuery] string? expectedUuid, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteHaPolicyAsync(node, name, expectedUuid, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("{node}/replications")]
    [ProducesResponseType<Response<IReadOnlyList<ReplicationJobResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListReplications(string node, CancellationToken cancellationToken)
    {
        return FromResult(await service.ListReplicationsAsync(node, cancellationToken));
    }

    [HttpPost("{node}/vms/{name}/replications")]
    [ProducesResponseType<Response<ReplicationJobResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateReplication(string node, string name, CreateReplicationJobRequest? request, CancellationToken cancellationToken)
    {
        return FromResult(await service.CreateReplicationAsync(node, name, request, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("{node}/replications/{id}")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteReplication(string node, string id, CancellationToken cancellationToken)
    {
        return FromResult(await service.DeleteReplicationAsync(node, id, Actor(), Correlation(), cancellationToken));
    }
}

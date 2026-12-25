using Control.Images;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/images")]
public sealed class ImagesController(ImageManagementService imageService) : AdminControllerBase
{
    [HttpGet("versions")]
    [ProducesResponseType<Response<IReadOnlyList<ImageVersion>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Versions([FromQuery] int limit = 100, CancellationToken cancellationToken = default)
    {
        return FromResult(await imageService.ListVersionsAsync(Actor(), limit, cancellationToken));
    }

    [HttpGet("versions/{id}")]
    [ProducesResponseType<Response<ImageVersion>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Version(string id, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.GetVersionAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("versions")]
    [ProducesResponseType<Response<ImageVersion>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateVersion(ImageVersionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.CreateVersionAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("versions/{id}")]
    [ProducesResponseType<Response<ImageVersion>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateVersion(string id, ImageVersionStateInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.UpdateVersionAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("versions/{id}/replicas")]
    [ProducesResponseType<Response<IReadOnlyList<ImageNodeReplica>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Replicas(string id, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.ListReplicasAsync(id, Actor(), cancellationToken));
    }

    [HttpGet("directory")]
    [AdminSuperAdmin]
    [ProducesResponseType<Response<ImageDirectoryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ImageDirectory([FromQuery] string node, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.GetDirectoryAsync(node, Actor(), cancellationToken));
    }

    [HttpPost("pathregistrations")]
    [AdminSuperAdmin]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RegisterPath(ImagePathRegistrationInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.RegisterPathAsync(input, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("uploads/{id}")]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Upload(string id, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.GetUploadAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("uploads/{id}/cancel")]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelUpload(string id, ImageRevisionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.CancelUploadAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("uploads/{id}/reconcile")]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReconcileUpload(string id, ImageRevisionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.ReconcileUploadAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("uploads/{id}/abort")]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AbortUpload(string id, ImageRevisionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.AbortUploadAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("uploads/existing")]
    [AdminSuperAdmin]
    [ProducesResponseType<Response<ImageUploadIntent>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RegisterExisting(ImageExistingRegistrationInput input, CancellationToken cancellationToken)
    {
        return FromResult(await imageService.RegisterExistingAsync(input, IdempotencyKey(), Actor(), Correlation(), cancellationToken));
    }
}

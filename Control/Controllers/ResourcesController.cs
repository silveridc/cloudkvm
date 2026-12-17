using Control.Resources;
using Control.Security;
using Control.Services;

namespace Control.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("/api/v{version:apiVersion}/admin/resources")]
public sealed class ResourcesController(ResourceDirectoryService directoryService) : AdminControllerBase
{
    [HttpGet("regions")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<IReadOnlyList<RegionResource>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Regions(CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.ListRegionsAsync(Actor(), cancellationToken));
    }

    [HttpGet("regions/{id}")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<RegionResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Region(string id, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.GetRegionAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("regions")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<RegionResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateRegion(RegionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.CreateRegionAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("regions/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<RegionResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateRegion(string id, RegionInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.UpdateRegionAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("regions/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteRegion(string id, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.DeleteRegionAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("nodegroups")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<IReadOnlyList<NodeGroupResource>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Groups(CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.ListNodeGroupsAsync(Actor(), cancellationToken));
    }

    [HttpGet("nodegroups/{id}")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<NodeGroupResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Group(string id, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.GetNodeGroupAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("nodegroups")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<NodeGroupResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateGroup(NodeGroupInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.CreateNodeGroupAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("nodegroups/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<NodeGroupResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateGroup(string id, NodeGroupInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.UpdateNodeGroupAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("nodegroups/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteGroup(string id, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.DeleteNodeGroupAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("nodes")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<IReadOnlyList<NodeResource>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Nodes(CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.ListNodesAsync(Actor(), cancellationToken));
    }

    [HttpGet("nodes/{id}")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<NodeResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Node(string id, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.GetNodeAsync(id, Actor(), cancellationToken));
    }

    [HttpPost("nodes")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<NodeResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateNode(NodeInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.CreateNodeAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("nodes/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<NodeResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateNode(string id, NodeInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.UpdateNodeAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("nodes/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteNode(string id, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.DeleteNodeAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }

    [HttpPost("nodes/{id}/check")]
    [AdminPermission("nodes.read")]
    [ProducesResponseType<Response<NodeCheckResult>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Check(string id, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.CheckNodeAsync(id, Actor(), Correlation(), cancellationToken));
    }

    [HttpGet("images")]
    [AdminPermission("inventory.read")]
    [ProducesResponseType<Response<IReadOnlyList<ImageResource>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Images(CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.ListImagesAsync(cancellationToken));
    }

    [HttpGet("images/{id}")]
    [AdminPermission("inventory.read")]
    [ProducesResponseType<Response<ImageResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Image(string id, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.GetImageAsync(id, cancellationToken));
    }

    [HttpPost("images")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<ImageResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateImage(ImageInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.CreateImageAsync(input, Actor(), Correlation(), cancellationToken));
    }

    [HttpPut("images/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<ImageResource>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateImage(string id, ImageInput input, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.UpdateImageAsync(id, input, Actor(), Correlation(), cancellationToken));
    }

    [HttpDelete("images/{id}")]
    [AdminPermission("resources.write")]
    [ProducesResponseType<Response<DeletedResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteImage(string id, [FromQuery] long revision, CancellationToken cancellationToken)
    {
        return FromResult(await directoryService.DeleteImageAsync(id, revision, Actor(), Correlation(), cancellationToken));
    }
}

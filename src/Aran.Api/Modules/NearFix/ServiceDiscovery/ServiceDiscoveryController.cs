using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.ServiceDiscovery;

[ApiController]
[Route("api/service-discovery")]
public sealed class ServiceDiscoveryController : ControllerBase
{
    private readonly IServiceDiscoveryService _service;

    public ServiceDiscoveryController(IServiceDiscoveryService service)
    {
        _service = service;
    }

    [HttpGet("search")]
    public async Task<ActionResult<IReadOnlyList<ServiceDiscoveryProviderResponse>>> Search(
        [FromQuery] ServiceDiscoverySearchRequest request,
        CancellationToken cancellationToken)
    {
        return Ok(await _service.SearchAsync(request, cancellationToken));
    }

    [HttpGet("categories")]
    public async Task<ActionResult<IReadOnlyList<ServiceDiscoveryCategoryResponse>>> Categories(
        CancellationToken cancellationToken)
    {
        return Ok(await _service.GetCategoriesAsync(cancellationToken));
    }
}

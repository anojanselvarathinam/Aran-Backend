using Aran.Api.Services;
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

    /// <summary>
    /// Readable address for the customer's GPS point ("Galle Road, Kollupitiya, Colombo").
    /// Returns 404 when the place cannot be resolved, so the app can fall back to its offline label.
    /// </summary>
    [HttpGet("reverse-geocode")]
    public async Task<ActionResult<ReverseGeocodeResult>> ReverseGeocode(
        [FromQuery] double latitude,
        [FromQuery] double longitude,
        [FromServices] IReverseGeocodingService geocoder,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            return BadRequest(new { message = "Invalid coordinates." });

        var result = await geocoder.ReverseAsync(latitude, longitude, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }
}

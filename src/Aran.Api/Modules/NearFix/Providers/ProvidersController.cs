using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Providers;

[ApiController]
[Route("api/providers")]
public sealed class ProvidersController : ControllerBase
{
    private readonly IProviderService _providerService;

    public ProvidersController(IProviderService providerService)
    {
        _providerService = providerService;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProviderResponse>>> List(
        [FromQuery, Range(1, ProviderService.MaximumPageNumber)] int page = 1,
        [FromQuery, Range(1, ProviderService.MaximumPageSize)] int pageSize = 20,
        [FromQuery] Guid? categoryId = null,
        CancellationToken cancellationToken = default)
    {
        if (categoryId == Guid.Empty)
        {
            return BadRequest("Category ID must be a non-empty UUID.");
        }

        return Ok(await _providerService.GetProvidersAsync(page, pageSize, categoryId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProviderResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var provider = await _providerService.GetProviderByIdAsync(id, cancellationToken);
        return provider is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Provider not found.")
            : Ok(provider);
    }

    /// <summary>
    /// The provider's mobile number for the app's Call button. Signed-in users only, so
    /// numbers are not handed out to anonymous scrapers; the public profile stays phone-free.
    /// </summary>
    [Authorize]
    [HttpGet("{id:guid}/contact")]
    public async Task<ActionResult<ProviderContactResponse>> GetContact(Guid id, CancellationToken cancellationToken)
    {
        var contact = await _providerService.GetProviderContactAsync(id, cancellationToken);
        return contact is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Provider phone number not available.")
            : Ok(contact);
    }

    [HttpGet("nearby")]
    public async Task<ActionResult<IReadOnlyList<NearbyProviderResponse>>> Nearby(
        [FromQuery, Range(-90, 90)] double latitude,
        [FromQuery, Range(-180, 180)] double longitude,
        [FromQuery, Range(double.Epsilon, ProviderService.MaximumNearbyRadiusMeters)] double radiusMeters = 5_000,
        [FromQuery, Range(1, ProviderService.MaximumPageNumber)] int page = 1,
        [FromQuery, Range(1, ProviderService.MaximumPageSize)] int pageSize = 20,
        [FromQuery] Guid? categoryId = null,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude)
            || !double.IsFinite(radiusMeters) || categoryId == Guid.Empty)
        {
            return BadRequest("Coordinates, radius, or category ID are invalid.");
        }

        return Ok(await _providerService.GetNearbyProvidersAsync(
            latitude, longitude, radiusMeters, page, pageSize, categoryId, cancellationToken));
    }

    [HttpPost]
    [Microsoft.AspNetCore.Authorization.Authorize(AuthenticationSchemes = "Bearer")]
    [Aran.Api.Controllers.RoleApplicationException]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ProviderResponse>> Create(ProviderCreateRequest request,
        [FromServices] ProviderProvisioningService provisioning, CancellationToken cancellationToken)
    {
        var provider = await provisioning.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = provider.ProviderId }, provider);
    }

    [HttpPut("{id:guid}")]
    [ProviderManagementUnavailable]
    public IActionResult Update(Guid id, ProviderUpdateRequest request) => StatusCode(StatusCodes.Status503ServiceUnavailable);

    [HttpPatch("{id:guid}/status")]
    [ProviderManagementUnavailable]
    public IActionResult UpdateStatus(Guid id, ProviderStatusUpdateRequest request) => StatusCode(StatusCodes.Status503ServiceUnavailable);
}

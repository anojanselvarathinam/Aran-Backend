using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Providers;

[ApiController, Route("api/providers"), ServiceCatalogException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderServicesController(IProviderServiceRegistrations registrations) : ControllerBase
{
    [HttpGet("{id:guid}/services"), AllowAnonymous]
    public async Task<ActionResult<ServiceResponse[]>> List(Guid id, CancellationToken ct)
        => Ok(await registrations.ListAsync(id, ct));

    [HttpPost("me/services"), Authorize(Policy = "NearFixServiceProvider")]
    [ProducesResponseType<ProviderServiceRegistrationResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ProviderServiceRegistrationResponse>> Register(RegisterProviderServiceRequest request, CancellationToken ct)
    {
        var registration = await registrations.RegisterAsync(request.ServiceId, ct);
        return CreatedAtAction(nameof(List), new { id = registration.ProviderId }, registration);
    }

    [HttpDelete("me/services/{serviceId:guid}"), Authorize(Policy = "NearFixServiceProvider")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remove(Guid serviceId, CancellationToken ct)
    {
        await registrations.RemoveAsync(serviceId, ct);
        return NoContent();
    }
}

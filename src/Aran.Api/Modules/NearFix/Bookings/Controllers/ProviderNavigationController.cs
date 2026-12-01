using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/jobs"), Authorize(Policy = "NearFixServiceProvider"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderNavigationController(ProviderNavigationService service) : ControllerBase
{
    [HttpGet("{id:guid}/navigation")]
    public async Task<IActionResult> Navigation(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, ct));
}

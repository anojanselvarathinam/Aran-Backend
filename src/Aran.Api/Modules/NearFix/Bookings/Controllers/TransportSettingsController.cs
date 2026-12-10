using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/admin/nearfix/settings/transport-charge"), Authorize(Policy = "SharedAdmin"), BookingException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminTransportSettingsController(TransportSettingService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<TransportRateResponse>> Read(CancellationToken ct)
        => Ok(await service.ReadAdminAsync(ct));

    [HttpPut]
    public async Task<ActionResult<TransportRateResponse>> Update(
        [FromBody] TransportRateUpdate update, CancellationToken ct)
        => Ok(await service.UpdateAsync(update, ct));
}

[ApiController, Route("api/nearfix/settings/transport-charge"), Authorize(Policy = "SharedNormalUser")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TransportSettingsController(TransportSettingService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<TransportRateResponse>> Read(CancellationToken ct)
        => Ok(await service.ReadAsync(ct));
}

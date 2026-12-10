using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

[ApiController, Route("api/admin/nearfix/services/{id:guid}/labour-charge"),
 Authorize(Policy = "SharedAdmin"), ServiceCatalogException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminServiceLabourChargeController(ServiceLabourChargeService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<LabourChargeResponse>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, ct));

    [HttpPut]
    public async Task<ActionResult<LabourChargeResponse>> Update(Guid id,
        LabourChargeUpdateRequest request, CancellationToken ct)
        => Ok(await service.UpdateAsync(id, request, ct));

    [HttpGet("history")]
    public async Task<ActionResult<LabourChargeHistoryItem[]>> History(Guid id, CancellationToken ct)
        => Ok(await service.HistoryAsync(id, ct));
}

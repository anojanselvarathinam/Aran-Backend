using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/complaints"), Authorize, JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NearFixComplaintsController(NearFixComplaintService service) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<ComplaintView>> Submit([FromBody] ComplaintSubmitRequest request,
        CancellationToken ct) => Ok(await service.SubmitAsync(request, ct));

    [HttpGet]
    public async Task<ActionResult<ComplaintPage<ComplaintView>>> List(int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.MyListAsync(page, pageSize, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ComplaintView>> Read(Guid id, CancellationToken ct)
        => Ok(await service.MyReadAsync(id, ct));

    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<ComplaintHistoryView[]>> History(Guid id, CancellationToken ct)
        => Ok(await service.MyHistoryAsync(id, ct));
}

[ApiController, Route("api/admin/nearfix/complaints"), Authorize(Policy = "SharedAdmin"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminNearFixComplaintsController(NearFixComplaintService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ComplaintPage<ComplaintAdminDetail>>> List(int page = 1,
        int pageSize = 20, string? status = null, string? category = null,
        string? complainantRole = null, CancellationToken ct = default)
        => Ok(await service.AdminListAsync(page, pageSize, status, category, complainantRole, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ComplaintAdminDetail>> Read(Guid id, CancellationToken ct)
        => Ok(await service.AdminReadAsync(id, ct));

    [HttpPatch("{id:guid}/start-review")]
    public async Task<ActionResult<ComplaintAdminDetail>> StartReview(Guid id, CancellationToken ct)
        => Ok(await service.TransitionAsync(id, ComplaintStatuses.UnderReview, null, ct));

    [HttpPatch("{id:guid}/resolve")]
    public async Task<ActionResult<ComplaintAdminDetail>> Resolve(Guid id,
        [FromBody] ComplaintDecisionRequest request, CancellationToken ct)
        => Ok(await service.TransitionAsync(id, ComplaintStatuses.Resolved, request, ct));

    [HttpPatch("{id:guid}/reject")]
    public async Task<ActionResult<ComplaintAdminDetail>> Reject(Guid id,
        [FromBody] ComplaintDecisionRequest request, CancellationToken ct)
        => Ok(await service.TransitionAsync(id, ComplaintStatuses.Rejected, request, ct));
}

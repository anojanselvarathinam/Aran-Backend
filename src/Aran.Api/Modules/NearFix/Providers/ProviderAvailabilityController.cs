using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Modules.NearFix.Providers;

[ApiController, Route("api/providers"), ServiceCatalogException, ProviderAvailabilityException]
[Authorize(Policy = "NearFixServiceProvider")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderAvailabilityController(IProviderAvailabilityService service) : ControllerBase
{
    [HttpGet("me/schedule")]
    public async Task<IActionResult> Schedule([FromServices] ProviderScheduleService schedules, CancellationToken ct)
    {
        var schedule = await schedules.MineAsync(ct);
        return schedule is null ? NoContent() : Ok(schedule);
    }
    [HttpPut("me/schedule")]
    public async Task<ActionResult<ProviderSchedule>> SetSchedule(SetProviderScheduleRequest request,
        [FromServices] ProviderScheduleService schedules, CancellationToken ct) => Ok(await schedules.SetAsync(request, ct));
    [HttpGet("me/availability")]
    public async Task<ActionResult<AvailabilityResponse>> Mine(CancellationToken ct) => Ok(await service.MineAsync(ct));
    [HttpPut("me/availability")]
    public async Task<ActionResult<AvailabilityResponse>> Set(SetAvailabilityRequest request, CancellationToken ct) => Ok(await service.SetAsync(request, ct));
    [AllowAnonymous, HttpGet("{id:guid}/availability")]
    public async Task<ActionResult<AvailabilityResponse>> Public(Guid id, CancellationToken ct) => Ok(await service.PublicAsync(id, ct));
    [HttpGet("me/active-job")]
    public async Task<ActionResult<ActiveProviderJobResponse>> Job(CancellationToken ct) => Ok(await service.ActiveJobAsync(ct));
    [HttpPost("me/inactivity-confirmation")]
    public async Task<ActionResult<AvailabilityResponse>> Confirm(CancellationToken ct) => Ok(await service.ConfirmAsync(ct));
    [HttpPost("me/reactivation-request")]
    [ProducesResponseType<ProviderReactivationRequest>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<ProviderReactivationRequest>> Reactivate(CancellationToken ct) => Accepted(await service.RequestReactivationAsync(ct));
}

[ApiController, Route("api/admin/providers/reactivation-requests"), Authorize(Policy = "SharedAdmin")]
[ServiceCatalogException, ProviderAvailabilityException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderReactivationController(IProviderAvailabilityService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ProviderReactivationRequest[]>> List(int page = 1, int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.RequestsAsync(page, pageSize, ct));
    [HttpPatch("{id:guid}/approve")]
    public async Task<ActionResult<ProviderReactivationRequest>> Approve(Guid id, ReviewProviderReactivationRequest request, CancellationToken ct)
        => Ok(await service.ReviewAsync(id, true, request, ct));
    [HttpPatch("{id:guid}/reject")]
    public async Task<ActionResult<ProviderReactivationRequest>> Reject(Guid id, ReviewProviderReactivationRequest request, CancellationToken ct)
        => Ok(await service.ReviewAsync(id, false, request, ct));
}

public sealed class ProviderAvailabilityExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not ProviderJobStateUnavailableException) return;
        context.Result = new ObjectResult(new ProblemDetails { Status = 503,
            Title = "Authoritative job state is unavailable.", Detail = "This operation requires Booking/Jobs integration." }) { StatusCode = 503 };
        context.ExceptionHandled = true;
    }
}

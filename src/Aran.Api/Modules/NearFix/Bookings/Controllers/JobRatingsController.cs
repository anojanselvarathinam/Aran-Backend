using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/jobs/{id:guid}/reviews"), Authorize, JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class JobRatingsController(JobRatingService service) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<RatingView>> Submit(Guid id, [FromBody] RatingSubmitRequest request,
        CancellationToken ct) => Ok(await service.SubmitAsync(id, request, ct));

    [HttpGet]
    public async Task<ActionResult<RatingView[]>> List(Guid id, CancellationToken ct)
        => Ok(await service.JobReviewsAsync(id, ct));

    [HttpPatch("{ratingId:guid}/report")]
    public async Task<IActionResult> Report(Guid id, Guid ratingId,
        [FromBody] RatingReasonRequest request, CancellationToken ct)
    {
        await service.ReportAsync(id, ratingId, request, ct);
        return NoContent();
    }
}

[ApiController, Route("api/nearfix"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RatingSummariesController(JobRatingService service) : ControllerBase
{
    [HttpGet("providers/{id:guid}/reviews")]
    public async Task<IActionResult> ProviderReviews(Guid id, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(new { Summary = await service.ProviderSummaryAsync(id, ct),
            Reviews = await service.ProviderReviewsAsync(id, page, pageSize, ct) });

    [HttpGet("jobs/{id:guid}/customer-rating"), Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<RatingSummary>> CustomerRating(Guid id, CancellationToken ct)
        => Ok(await service.CustomerSummaryAsync(id, ct));
}

[ApiController, Route("api/admin/nearfix/reviews"), Authorize(Policy = "SharedAdmin"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminRatingsController(JobRatingService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(int page = 1, int pageSize = 20,
        string? status = null, CancellationToken ct = default)
        => Ok(await service.AdminListAsync(page, pageSize, status, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RatingAdminDetail>> Read(Guid id, CancellationToken ct)
        => Ok(await service.AdminReadAsync(id, ct));

    [HttpPatch("{id:guid}/moderation")]
    public async Task<ActionResult<RatingAdminDetail>> Moderate(Guid id,
        [FromBody] RatingModerationRequest request, CancellationToken ct)
        => Ok(await service.ModerateAsync(id, request, ct));
}

using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/jobs/{id:guid}"), Authorize, JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class JobEvidenceController(JobEvidenceService service) : ControllerBase
{
    [HttpPost("arrival"), Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<ArrivalResponse>> ReportArrival(Guid id,
        ReportArrivalRequest request, CancellationToken ct)
        => Ok(await service.ReportArrivalAsync(id, request, ct));

    [HttpGet("arrival"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<ArrivalResponse>> ReadArrival(Guid id, CancellationToken ct)
        => Ok(await service.ReadArrivalAsync(id, ct));

    [HttpPatch("arrival/confirm"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<ArrivalResponse>> ConfirmArrival(Guid id,
        ArrivalDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideArrivalAsync(id, request, true, ct));

    [HttpPatch("arrival/dispute"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<ArrivalResponse>> DisputeArrival(Guid id,
        ArrivalDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideArrivalAsync(id, request, false, ct));

    [HttpPatch("completion/reject"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<CompletionReviewResponse>> RejectCompletion(Guid id,
        CompletionRejectionRequest request, CancellationToken ct)
        => Ok(await service.RejectCompletionAsync(id, request.Reason, ct));

    [HttpPost("report-issue"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<JobIssueResponse>> ReportIssue(Guid id,
        JobIssueRequest request, CancellationToken ct)
        => Ok(await service.ReportIssueAsync(id, request, ct));
}

[ApiController, Route("api/admin/nearfix/jobs/completion-review"),
 Authorize(Policy = "SharedAdmin"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminJobReviewController(JobEvidenceService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Queue(int page = 1, int pageSize = 25,
        string? status = null, Guid? providerId = null, Guid? customerId = null,
        CancellationToken ct = default)
        => Ok(await service.ReviewQueuePageAsync(page, pageSize, status, providerId, customerId, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CompletionReviewResponse>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadReviewAsync(id, ct));

    [HttpGet("{id:guid}/case")]
    public async Task<ActionResult<AdminJobCaseResponse>> ReadCase(Guid id, CancellationToken ct)
        => Ok(await service.ReadCaseAsync(id, ct));

    [HttpPost("{id:guid}/no-confirmation")]
    public async Task<ActionResult<CompletionReviewResponse>> OpenNoConfirmation(Guid id, CancellationToken ct)
        => Ok(await service.OpenNoConfirmationReviewAsync(id, ct));

    [HttpPatch("{id:guid}/review")]
    public async Task<ActionResult<CompletionReviewResponse>> MarkReviewed(Guid id,
        CompletionReviewNoteRequest request, CancellationToken ct)
        => Ok(await service.MarkReviewedAsync(id, request.Note, ct));

    [HttpPatch("~/api/admin/nearfix/jobs/{id:guid}/resolve-dispute")]
    public async Task<ActionResult<JobResolutionResponse>> Resolve(Guid id,
        JobResolutionRequest request, CancellationToken ct)
        => Ok(await service.ResolveAsync(id, request, ct));
}

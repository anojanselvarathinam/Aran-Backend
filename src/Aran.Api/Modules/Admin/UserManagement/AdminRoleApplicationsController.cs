using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Controllers;

[ApiController, Authorize(Policy = "SharedAdmin")]
[Route("api/admin/role-applications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleApplicationException]
public sealed class AdminRoleApplicationsController(IRoleApplicationReviewService reviews, ProviderIdentityService identity) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<RoleApplicationPage<AdminRoleApplicationResponse>>> List([FromQuery] RoleApplicationQuery query, CancellationToken cancellationToken)
        => Ok(await reviews.GetAsync(query, cancellationToken));

    [HttpPatch("{id}/approve")]
    public async Task<ActionResult<AdminRoleApplicationResponse>> Approve(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken)
        => Ok(await reviews.ApproveAsync(id, request, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<AdminRoleApplicationResponse>> Detail(Guid id, CancellationToken cancellationToken)
        => Ok(await reviews.GetDetailAsync(id, cancellationToken));

    [HttpPatch("{id}/reject")]
    public async Task<ActionResult<AdminRoleApplicationResponse>> Reject(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken)
        => Ok(await reviews.RejectAsync(id, request, cancellationToken));

    [HttpGet("{id:guid}/identity")]
    public Task<ProviderIdentityResponse> Identity(Guid id, CancellationToken cancellationToken)
        => identity.GetAdminAsync(id, cancellationToken);

    [HttpGet("{id:guid}/identity/{side:regex(^(front|back|face)$)}")]
    public async Task<IActionResult> IdentityImage(Guid id, string side, CancellationToken cancellationToken)
    {
        var image = await identity.OpenAsync(id, side, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image.Content, image.ContentType);
    }

    [HttpPatch("{id:guid}/identity/approve")]
    public Task<ProviderIdentityResponse> ApproveIdentity(Guid id, CancellationToken cancellationToken)
        => identity.ReviewAsync(id, "approve", null, cancellationToken);

    [HttpPatch("{id:guid}/identity/reject")]
    public Task<ProviderIdentityResponse> RejectIdentity(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken)
        => identity.ReviewAsync(id, "reject", request.ReviewNotes, cancellationToken);

    [HttpPatch("{id:guid}/identity/correction")]
    public Task<ProviderIdentityResponse> RequestIdentityCorrection(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken)
        => identity.ReviewAsync(id, "correction", request.ReviewNotes, cancellationToken);
}

using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Controllers;

[ApiController, Authorize(Policy = "SharedAdmin")]
[Route("api/admin/role-applications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleApplicationException]
public sealed class AdminRoleApplicationsController(IRoleApplicationReviewService reviews) : ControllerBase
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
}

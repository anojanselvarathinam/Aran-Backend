using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Controllers;

[ApiController, Authorize(Policy = "SharedAdmin")]
[Route("api/admin/users/{userId}/roles")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleManagementException]
public sealed class AdminRolesController(IRoleManagementService roles) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AssignedRoleResponse[]>> Get(Guid userId, CancellationToken cancellationToken)
        => Ok(await roles.GetAsync(userId, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<AssignedRoleResponse>> Assign(Guid userId, AssignRoleRequest request, CancellationToken cancellationToken)
    {
        var result = await roles.AssignAsync(userId, request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { userId }, result);
    }

    [HttpDelete("{roleId}")]
    public async Task<IActionResult> Remove(Guid userId, Guid roleId, CancellationToken cancellationToken)
    {
        await roles.RemoveAsync(userId, roleId, cancellationToken);
        // Fail closed even if a replacement service accidentally returns normally.
        return Conflict(new ProblemDetails { Status = 409, Title = "Role removal is unavailable." });
    }
}

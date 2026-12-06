using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.Admin.Dashboard;

[ApiController, Authorize(Policy = "SharedAdmin"), Route("api/admin/dashboard")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SharedDashboardController(AranDbContext db) : ControllerBase
{
    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var totalUsers = await db.Users.AsNoTracking()
            .CountAsync(user => !user.UserRoles.Any(role =>
                role.Role.RoleCode == "admin" && role.Role.Scope == "shared"), ct);
        return Ok(new SharedDashboardSummaryDto(totalUsers));
    }
}

public sealed record SharedDashboardSummaryDto(int TotalUsers);

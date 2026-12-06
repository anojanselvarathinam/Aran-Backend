using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.Admin.UserManagement;

[ApiController, Authorize(Policy = "SharedAdmin"), Route("api/admin/accounts")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminAccountsController(AranDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery, Range(1, 1000000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 100, CancellationToken ct = default)
    {
        var users = db.Users.AsNoTracking().Where(user => !user.UserRoles.Any(role =>
            role.Role.RoleCode == "admin" && role.Role.Scope == "shared"));
        var totalCount = await users.LongCountAsync(ct);
        var items = await users.OrderBy(user => user.UserId).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(user => new {
                user.UserId, user.AccountStatus,
                Roles = user.UserRoles.Select(role => new { role.Role.RoleCode, role.Role.Scope }).ToArray()
            }).ToArrayAsync(ct);
        return Ok(new { items, page, pageSize, totalCount });
    }
}

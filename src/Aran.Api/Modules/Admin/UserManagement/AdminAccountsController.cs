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

    [HttpGet("/api/admin/guests")]
    public async Task<IActionResult> GuestList([FromQuery, Range(1, 1000000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 100, CancellationToken ct = default)
    {
        var accounts = db.GuestAccounts.AsNoTracking();
        var totalCount = await accounts.LongCountAsync(ct);
        var items = await accounts.OrderByDescending(account => account.CreatedAtUtc)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(account => new
            {
                account.GuestId,
                account.CreatedAtUtc,
                account.UsedRequests,
                MaximumRequests = 3,
                RemainingRequests = 3 - account.UsedRequests,
                account.AgreementVersion,
                account.AgreementAcceptedAtUtc,
                account.ConvertedUserId,
                account.ConvertedAtUtc,
                HasActiveSession = db.GuestSessions.Any(session =>
                    session.GuestId == account.GuestId &&
                    session.RevokedAtUtc == null &&
                    session.ExpiresAtUtc > DateTime.UtcNow)
            }).ToArrayAsync(ct);
        return Ok(new { items, page, pageSize, totalCount });
    }
}

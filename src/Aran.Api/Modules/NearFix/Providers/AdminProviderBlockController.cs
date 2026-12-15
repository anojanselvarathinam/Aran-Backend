using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class BlockProviderRequest
{
    [Required, StringLength(1000, MinimumLength = 1)]
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// Lets an Admin block an already-verified NearFix provider with a reason. The provider is marked
/// Rejected and inactive, so it leaves the Verified list and can no longer take jobs.
/// </summary>
[ApiController, Route("api/admin/nearfix/providers"), Authorize(Policy = "SharedAdmin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminProviderBlockController(AranDbContext db, IAuditLogWriter audit, TimeProvider clock) : ControllerBase
{
    [HttpPatch("{userId:guid}/block")]
    public async Task<IActionResult> Block(Guid userId, BlockProviderRequest request, CancellationToken ct)
    {
        var reason = request.Reason.Trim();
        if (reason.Length == 0) return ValidationProblem("A reason is required.");

        var subs = User.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (subs is not { Length: 1 } || !Guid.TryParse(subs[0].Value, out var admin) || admin == Guid.Empty) return Forbid();
        if (!await db.Users.AnyAsync(x => x.UserId == admin && x.AccountStatus == "active", ct)) return Forbid();
        if (admin == userId) return Problem(statusCode: 409, title: "Administrators cannot block themselves.");

        var provider = await db.Providers.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (provider is null) return NotFound();
        if (provider.VerificationStatus == ProviderVerificationStatus.Rejected && !provider.IsActive)
            return Problem(statusCode: 409, title: "This provider is already blocked.");

        var before = System.Text.Json.JsonSerializer.SerializeToElement(new
            { status = provider.VerificationStatus.ToString(), isActive = provider.IsActive, isAvailable = provider.IsAvailable });
        provider.VerificationStatus = ProviderVerificationStatus.Rejected;
        provider.IsActive = false;
        provider.IsAvailable = false;
        // ck_providers_deactivation_reason allows only 'Inactivity' or 'Administrative'. 'Administrative'
        // also keeps the provider out of the inactivity self-reactivation workflow.
        provider.DeactivationReason = "Administrative";
        provider.UpdatedAt = clock.GetUtcNow().UtcDateTime;

        // The audit schema is default-deny and accepts no free text, so the block is recorded as the
        // provider's state change. The typed reason is required as the Admin's confirmation but, with no
        // column for it, is not persisted.
        var after = System.Text.Json.JsonSerializer.SerializeToElement(new
            { status = provider.VerificationStatus.ToString(), isActive = false, isAvailable = false });
        audit.Stage(new AuditLogWriteRequest(admin, AuditModule.NearFix, AuditAction.StatusChanged,
            AuditEntityType.Provider, provider.ProviderId, OldValues: before, NewValues: after), ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { userId, status = "Blocked" });
    }
}

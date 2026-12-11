using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Controllers;

public sealed class ChangePasswordRequest
{
    [Required, StringLength(128)]
    public string CurrentPassword { get; init; } = "";

    [Required, StringLength(128, MinimumLength = 8)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Signed-in user changes their own password (current password required).</summary>
[ApiController]
[Route("api/profiles/me/password")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PasswordChangeController(AranDbContext db, PasswordHashingService passwords,
    TimeProvider clock) : ControllerBase
{
    [HttpPut]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Change([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var subjects = User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty)
            return Unauthorized();

        var newPassword = request.NewPassword;
        if (!newPassword.Any(char.IsLetter) || !newPassword.Any(char.IsDigit)
            || newPassword.All(char.IsLetterOrDigit))
            return BadRequest(new { message = "Password must mix letters, numbers and a special character." });

        var credential = await db.UserCredentials.SingleOrDefaultAsync(x => x.UserId == id, ct);
        if (credential is null) return Unauthorized();
        if (!passwords.VerifyPassword(request.CurrentPassword, credential.PasswordHash))
            return BadRequest(new { message = "Current password is incorrect." });
        if (passwords.VerifyPassword(newPassword, credential.PasswordHash))
            return BadRequest(new { message = "New password must be different from the current password." });

        credential.PasswordHash = passwords.HashPassword(newPassword);
        credential.PasswordChangedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

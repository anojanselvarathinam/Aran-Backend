using Aran.Api.DTOs.Authentication;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Controllers;

[ApiController, AllowAnonymous, Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PasswordRecoveryController(PasswordRecoveryService recovery, ILogger<PasswordRecoveryController> logger) : ControllerBase
{
    [HttpPost("forgot-password"), HttpPost("forgot-password/resend-otp"), EnableRateLimiting("otp-request")]
    [ProducesResponseType<EmailOtpRequestResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestRecovery(EmailOtpRequest request, CancellationToken ct)
    {
        try { await recovery.RequestAsync(request.Email, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { logger.LogWarning("Password recovery delivery could not complete."); }
        return Accepted(new { message = "If the address is eligible, a recovery code will be sent." });
    }

    [HttpPost("forgot-password/verify-otp"), EnableRateLimiting("otp-verify")]
    [ProducesResponseType<PasswordResetAuthorization>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PasswordResetAuthorization>> Verify(EmailOtpVerifyRequest request, CancellationToken ct)
    {
        try
        {
            var result = await recovery.VerifyAsync(request.Email, request.Otp, ct);
            return result is null ? Unauthorized(new { message = "Invalid or expired recovery code." }) : Ok(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { message = "Password recovery is temporarily unavailable." }); }
    }

    [HttpPost("reset-password"), EnableRateLimiting("otp-verify")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Reset(ResetPasswordRequest request, CancellationToken ct)
    {
        try
        {
            return await recovery.ResetAsync(request, ct) ? NoContent()
                : Unauthorized(new { message = "Invalid or expired reset token." });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { message = "Password reset is temporarily unavailable." }); }
    }
}

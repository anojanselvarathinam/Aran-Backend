using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthenticationController : ControllerBase
{
    private readonly ILoginService _loginService;
    private readonly IEmailOtpRequestService _emailOtpRequestService;
    private readonly IEmailOtpVerificationService _emailOtpVerificationService;
    private readonly JwtTokenService _jwtTokenService;
    private readonly ILogger<AuthenticationController> _logger;
    private readonly IAdminSessionService _adminSessions;
    private readonly MobileSessionService? _mobileSessions;

    public AuthenticationController(
        ILoginService loginService,
        IEmailOtpRequestService emailOtpRequestService,
        IEmailOtpVerificationService emailOtpVerificationService,
        JwtTokenService jwtTokenService,
        ILogger<AuthenticationController> logger,
        IAdminSessionService adminSessions,
        MobileSessionService? mobileSessions = null)
    {
        _loginService = loginService;
        _emailOtpRequestService = emailOtpRequestService;
        _emailOtpVerificationService = emailOtpVerificationService;
        _jwtTokenService = jwtTokenService;
        _logger = logger;
        _adminSessions = adminSessions;
        _mobileSessions = mobileSessions;
    }

    [AllowAnonymous]
    [HttpPost("otp/verify")]
    [EnableRateLimiting("otp-verify")]
    [Consumes("application/json")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<LoginResponse>> VerifyEmailOtp(
        [FromBody] EmailOtpVerifyRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _emailOtpVerificationService.VerifyAsync(request.Email, request.Otp, cancellationToken);
            if (result.Kind != LoginResultKind.Authenticated || result.UserId is not Guid userId || result.Roles is null)
                return Unauthorized(new { message = "Invalid email or OTP." });

            if (!result.Roles.Any(x => x.RoleCode == "admin"))
                return await MobileLoginAsync(userId, result.CredentialVersion, cancellationToken);
            var token = _jwtTokenService.GenerateAccessToken(userId, result.Roles);
            var session = token.AdminSessionId is Guid adminSessionId
                ? await _adminSessions.CreateAsync(userId, adminSessionId, cancellationToken, result.CredentialVersion, true) : null;
            return Ok(new LoginResponse(userId, token.AccessToken, "Bearer", token.ExpiresAtUtc,
                result.Roles.Select(role => role.RoleCode).ToArray(), session?.RefreshToken, session?.AbsoluteExpiresAtUtc));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return SafeFailure(); }
    }

    /// <summary>
    /// Requests a login code. The same response is returned whether an
    /// eligible account exists or a delivery is completed.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("otp/request")]
    [EnableRateLimiting("otp-request")]
    [Consumes("application/json")]
    [ProducesResponseType<EmailOtpRequestResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<EmailOtpRequestResponse>> RequestEmailOtp(
        [FromBody] EmailOtpRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await _emailOtpRequestService.RequestOtpAsync(request.Email, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Keep the response identical for delivery and account outcomes.
            _logger.LogWarning("Email OTP request endpoint could not complete the request.");
        }

        return Accepted(new EmailOtpRequestResponse(
            "If the address is eligible, an OTP will be sent."));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<LoginResponse>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _loginService.LoginAsync(request, cancellationToken);
            if (result.Kind != LoginResultKind.Authenticated)
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            if (result.UserId is not Guid userId || result.Roles is null)
            {
                return SafeFailure();
            }

            if (!result.Roles.Any(x => x.RoleCode == "admin"))
                return await MobileLoginAsync(userId, result.CredentialVersion, cancellationToken);
            var generatedToken = _jwtTokenService.GenerateAccessToken(userId, result.Roles);
            var session = generatedToken.AdminSessionId is Guid adminSessionId
                ? await _adminSessions.CreateAsync(userId, adminSessionId, cancellationToken, result.CredentialVersion, true) : null;
            var response = new LoginResponse(
                userId,
                generatedToken.AccessToken,
                "Bearer",
                generatedToken.ExpiresAtUtc,
                result.Roles.Select(role => role.RoleCode).ToArray(), session?.RefreshToken, session?.AbsoluteExpiresAtUtc);

            return Ok(response);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return SafeFailure();
        }
    }

    [AllowAnonymous]
    [HttpPost("admin/refresh")]
    [EnableRateLimiting("admin-refresh")]
    [ProducesResponseType<AdminRefreshResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AdminRefreshResponse>> RefreshAdminToken(
        [FromBody] AdminRefreshRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _adminSessions.RefreshAsync(request.RefreshToken, cancellationToken);
            if (result is null) return Unauthorized(new { message = "The Admin session is invalid or expired." });
            return Ok(new AdminRefreshResponse(result.AccessToken, "Bearer", result.AccessExpiresAtUtc,
                result.RefreshToken, result.AbsoluteExpiresAtUtc));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            _logger.LogError("Admin token refresh failed due to an unexpected error.");
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Token refresh could not be completed." });
        }
    }

    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/activity")]
    [EnableRateLimiting("admin-activity")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RecordAdminActivity(CancellationToken cancellationToken)
    {
        if (!await _adminSessions.RecordActivityAsync(User, cancellationToken)) return Forbid();
        return NoContent();
    }

    [Authorize]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        try
        {
            var success = User.HasClaim("role", "admin")
                ? await _adminSessions.LogoutAsync(User, cancellationToken)
                : _mobileSessions is not null && await _mobileSessions.LogoutAsync(User, cancellationToken);
            if (!success) return Forbid();
            return NoContent();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            _logger.LogError("Logout failed due to an unexpected error.");
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Logout could not be completed." });
        }
    }

    private ObjectResult SafeFailure()
    {
        _logger.LogError("Login failed due to an unexpected error.");
        return StatusCode(
            StatusCodes.Status500InternalServerError,
            new { message = "Login could not be completed." });
    }

    private async Task<ActionResult<LoginResponse>> MobileLoginAsync(Guid user, DateTimeOffset? version, CancellationToken ct)
    {
        var result = _mobileSessions is null ? null : await _mobileSessions.CreateAsync(user, version, ct);
        return result is null ? Unauthorized(new { message = "The account is not eligible to sign in." }) : Ok(result);
    }

    [AllowAnonymous, HttpPost("refresh"), EnableRateLimiting("otp-verify")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<LoginResponse>> RefreshMobileToken(MobileRefreshRequest request, CancellationToken ct)
    {
        try
        {
            var result = _mobileSessions is null ? null : await _mobileSessions.RefreshAsync(request.RefreshToken, ct);
            return result is null ? Unauthorized(new { message = "The mobile session is invalid or expired." }) : Ok(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { message = "Token refresh is temporarily unavailable." }); }
    }
}

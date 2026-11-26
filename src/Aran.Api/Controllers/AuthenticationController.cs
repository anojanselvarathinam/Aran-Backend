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
public sealed class AuthenticationController : ControllerBase
{
    private readonly ILoginService _loginService;
    private readonly IEmailOtpRequestService _emailOtpRequestService;
    private readonly IEmailOtpVerificationService _emailOtpVerificationService;
    private readonly JwtTokenService _jwtTokenService;
    private readonly ILogger<AuthenticationController> _logger;

    public AuthenticationController(
        ILoginService loginService,
        IEmailOtpRequestService emailOtpRequestService,
        IEmailOtpVerificationService emailOtpVerificationService,
        JwtTokenService jwtTokenService,
        ILogger<AuthenticationController> logger)
    {
        _loginService = loginService;
        _emailOtpRequestService = emailOtpRequestService;
        _emailOtpVerificationService = emailOtpVerificationService;
        _jwtTokenService = jwtTokenService;
        _logger = logger;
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

            var token = _jwtTokenService.GenerateAccessToken(userId, result.Roles);
            return Ok(new LoginResponse(userId, token.AccessToken, "Bearer", token.ExpiresAtUtc,
                result.Roles.Select(role => role.RoleCode).ToArray()));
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
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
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

            var generatedToken = _jwtTokenService.GenerateAccessToken(userId, result.Roles);
            var response = new LoginResponse(
                userId,
                generatedToken.AccessToken,
                "Bearer",
                generatedToken.ExpiresAtUtc,
                result.Roles.Select(role => role.RoleCode).ToArray());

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

    private ObjectResult SafeFailure()
    {
        _logger.LogError("Login failed due to an unexpected error.");
        return StatusCode(
            StatusCodes.Status500InternalServerError,
            new { message = "Login could not be completed." });
    }
}

using Aran.Api.DTOs.Authentication;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class RegistrationController : ControllerBase
{
    private readonly IRegistrationService _registrationService;
    private readonly ILogger<RegistrationController> _logger;

    public RegistrationController(
        IRegistrationService registrationService,
        ILogger<RegistrationController> logger)
    {
        _registrationService = registrationService;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    [EnableRateLimiting("registration")]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RegisterResponse>> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _registrationService.RegisterAsync(request, cancellationToken);

            return result.Kind switch
            {
                RegistrationResultKind.Created => StatusCode(StatusCodes.Status201Created, result.Response),
                RegistrationResultKind.InvalidRole => BadRequest(new { message = "The requested role is not available for public registration." }),
                RegistrationResultKind.InvalidInput => BadRequest(new { message = "A valid Sri Lankan mobile number and Terms and Privacy acceptance are required." }),
                RegistrationResultKind.IncompleteProviderDetails => BadRequest(new { message = "Service provider registration requires a specialization, years of experience, a service area and a description." }),
                RegistrationResultKind.Conflict => Conflict(new { message = "An account with this email already exists. Please log in, or use a different email." }),
                RegistrationResultKind.RoleUnavailable => SafeFailure(),
                _ => SafeFailure()
            };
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
    [HttpPost("register/verify-otp")]
    [EnableRateLimiting("otp-verify")]
    public async Task<IActionResult> VerifyOtp([FromBody] RegistrationOtpVerifyRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (!await _registrationService.VerifyOtpAsync(request.Email, request.Otp, cancellationToken))
                return BadRequest(new { message = "The registration code is invalid or expired." });
            return Ok(new { message = "Email verified. You can now log in if your account is approved." });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return SafeFailure(); }
    }

    [AllowAnonymous]
    [HttpPost("register/resend-otp")]
    [EnableRateLimiting("otp-request")]
    public async Task<IActionResult> ResendOtp([FromBody] RegistrationOtpResendRequest request, CancellationToken cancellationToken)
    {
        try { await _registrationService.ResendOtpAsync(request.Email, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { _logger.LogWarning("Registration code resend could not complete."); }
        return Accepted(new { message = "If the address is eligible, a registration code will be sent." });
    }

    private ObjectResult SafeFailure()
    {
        _logger.LogError("Registration failed due to an unexpected error.");
        return StatusCode(
            StatusCodes.Status500InternalServerError,
            new { message = "Registration could not be completed." });
    }
}

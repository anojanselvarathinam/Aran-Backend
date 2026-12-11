using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Services.ExternalLogin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Controllers;

public sealed class ExternalLoginRequest
{
    /// <summary>"google" or "facebook".</summary>
    [Required, MaxLength(20)]
    public string Provider { get; set; } = "";

    /// <summary>Google ID token, or Facebook user access token.</summary>
    [Required, MaxLength(8192)]
    public string Token { get; set; } = "";
}

[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExternalLoginController(
    ExternalLoginService externalLogin,
    ILogger<ExternalLoginController> logger) : ControllerBase
{
    /// <summary>
    /// Signs in with Google or Facebook. Returns the same tokens as /api/auth/login.
    /// New accounts get the normal_user role; provider access still needs an
    /// approved role application.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("external")]
    [EnableRateLimiting("login")]
    [Consumes("application/json")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<LoginResponse>> Login(
        [FromBody] ExternalLoginRequest request, CancellationToken ct)
    {
        try
        {
            var result = await externalLogin.LoginAsync(request.Provider, request.Token, ct);
            return result.Outcome switch
            {
                ExternalLoginOutcome.Authenticated => Ok(result.Response),
                ExternalLoginOutcome.UnsupportedProvider => BadRequest(new { message = "Unsupported sign-in provider." }),
                ExternalLoginOutcome.NotConfigured => StatusCode(503, new { message = "This sign-in option is not available yet." }),
                ExternalLoginOutcome.InvalidToken => Unauthorized(new { message = "The sign-in could not be verified. Please try again." }),
                ExternalLoginOutcome.EmailRequired => UnprocessableEntity(new { message = "Your account did not share an email address. Please allow email access or sign up with email." }),
                ExternalLoginOutcome.EmailNotVerified => UnprocessableEntity(new { message = "Your email address is not verified with this provider." }),
                ExternalLoginOutcome.UsePasswordLogin => Conflict(new { message = "An account with this email already exists. Please log in with your email and password." }),
                _ => StatusCode(403, new { message = "The account is not eligible to sign in." }),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            logger.LogError("External sign-in failed due to an unexpected error.");
            return StatusCode(503, new { message = "Sign-in is temporarily unavailable. Please try again." });
        }
    }
}

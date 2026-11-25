using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthenticationController : ControllerBase
{
    private readonly ILoginService _loginService;
    private readonly JwtTokenService _jwtTokenService;
    private readonly ILogger<AuthenticationController> _logger;

    public AuthenticationController(
        ILoginService loginService,
        JwtTokenService jwtTokenService,
        ILogger<AuthenticationController> logger)
    {
        _loginService = loginService;
        _jwtTokenService = jwtTokenService;
        _logger = logger;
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

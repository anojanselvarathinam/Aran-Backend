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
                RegistrationResultKind.Conflict => Conflict(new { message = "Registration could not be completed due to a conflict." }),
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

    private ObjectResult SafeFailure()
    {
        _logger.LogError("Registration failed due to an unexpected error.");
        return StatusCode(
            StatusCodes.Status500InternalServerError,
            new { message = "Registration could not be completed." });
    }
}

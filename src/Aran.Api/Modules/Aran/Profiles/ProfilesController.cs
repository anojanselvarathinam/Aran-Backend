using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/profiles/me")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProfileException]
public sealed class ProfilesController(IProfileService profiles) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ProfileResponse>> Get(CancellationToken cancellationToken)
        => Result(await profiles.GetAsync(cancellationToken));

    [HttpPut]
    public async Task<ActionResult<ProfileResponse>> Update([FromBody] UpdateProfileRequest request, CancellationToken cancellationToken)
        => Result(await profiles.UpdateAsync(request, cancellationToken));

    [HttpPatch("image")]
    public async Task<ActionResult<ProfileResponse>> UpdateImage([FromBody] UpdateProfileImageRequest request, CancellationToken cancellationToken)
        => Result(await profiles.UpdateImageAsync(request, cancellationToken));

    private ActionResult<ProfileResponse> Result(ProfileResponse? profile)
        => profile is null ? NotFound() : Ok(profile);
}

// Keep error handling local: other modules' error contracts are unchanged.
public sealed class ProfileExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is UnauthorizedAccessException)
            context.Result = new ForbidResult();
        else if (context.Exception is ValidationException validation)
            context.Result = new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["profile"] = [validation.Message] }));
        else
        {
            for (Exception? error = context.Exception; error is not null; error = error.InnerException)
            {
                if (error is not DbException && error is not TimeoutException) continue;
                context.Result = new ObjectResult(new ProblemDetails
                {
                    Status = StatusCodes.Status503ServiceUnavailable,
                    Title = "Profiles are temporarily unavailable."
                }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
                break;
            }
        }
        context.ExceptionHandled = context.Result is not null;
    }
}

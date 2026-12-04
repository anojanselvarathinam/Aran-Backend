using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Administrative endpoints for rule-based advisory request screening and human review. This
/// controller remains inactive in production until the approved schema and integrations are available.
/// Screening never changes emergency request processing or approval state.
/// </summary>
[NonController]
[ApiController]
[Route("api/rescuelink")]
[ScreeningApiException]
public sealed class ScreeningController(IScreeningService screening) : ControllerBase
{
    /// <summary>Analyzes a persisted request using available trusted evidence; results are advisory.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/screening/{requestId:guid}/analyze")]
    [ProducesResponseType(typeof(ScreeningResultResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<ScreeningResultResponse>> Analyze(
        [FromRoute] Guid requestId, [FromBody] AnalyzeScreeningRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await screening.AdminAnalyzeRequestAsync(requestId, request, actorId, cancellationToken));
    }

    /// <summary>Lists pending human review, including flagged and insufficient-information results.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpGet("admin/screening/flagged")]
    [ProducesResponseType(typeof(IReadOnlyList<ScreeningResultResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<ScreeningResultResponse>>> GetPendingReview(CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await screening.AdminGetFlaggedRequestsAsync(actorId, cancellationToken));
    }

    /// <summary>Submits an advisory human review without changing the underlying request status.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPatch("admin/screening/{id:guid}/review")]
    [ProducesResponseType(typeof(ScreeningResultResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScreeningResultResponse>> Review(
        [FromRoute] Guid id, [FromBody] ReviewScreeningRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await screening.AdminReviewScreeningAsync(id, request, actorId, cancellationToken));
    }

    private Guid? TryGetActorId()
    {
        var subjects = User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        return subjects is { Length: 1 } && Guid.TryParse(subjects[0].Value, out var actorId) && actorId != Guid.Empty
            ? actorId : null;
    }
}

/// <summary>Maps screening validation and persistence failures to the existing API conventions.</summary>
public sealed class ScreeningApiExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            NotSupportedException => Problem(StatusCodes.Status501NotImplemented,
                "This screening operation is unavailable until its trusted request and evidence dependencies are integrated."),
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["screening"] = [validation.Message] })),
            ArgumentException argument => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["screening"] = [argument.Message] })),
            KeyNotFoundException => Problem(StatusCodes.Status404NotFound, "The screening result or relief request was not found."),
            UnauthorizedAccessException => new ForbidResult(),
            DbUpdateConcurrencyException => Problem(StatusCodes.Status409Conflict, "The screening review changed concurrently. Reload and try again."),
            InvalidOperationException => Problem(StatusCodes.Status409Conflict, context.Exception.Message),
            _ => null
        };
        context.ExceptionHandled = context.Result is not null;
    }

    private static ObjectResult Problem(int status, string title) =>
        new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

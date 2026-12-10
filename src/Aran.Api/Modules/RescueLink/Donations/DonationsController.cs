using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Donations;

/// <summary>
/// Donation endpoints. The donation schema (migration 20261205093329) is deployed, so these
/// routes are enabled in production.
/// </summary>
[ApiController]
[Route("api/rescuelink")]
[DonationApiException]
public sealed class DonationsController(
    IDonationService donations,
    Aran.Api.Modules.RescueLink.Volunteers.VolunteerTaskService? volunteerTasks = null) : ControllerBase
{
    /// <summary>Creates a free donation for the authenticated RescueLink donor.</summary>
    [Authorize(Policy = "RescueLinkDonor")]
    [HttpPost("donations")]
    [ProducesResponseType(typeof(DonationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DonationResponse>> CreateDonation(
        [FromBody] CreateDonationRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        if (volunteerTasks is not null)
            await volunteerTasks.ValidateReliefNeedAsync(request.ReliefRequestId, cancellationToken);
        var response = await donations.CreateDonationAsync(request, actorId, cancellationToken);
        // A volunteer-collection donation given to a relief need becomes an open volunteer task.
        if (volunteerTasks is not null)
            await volunteerTasks.CreateTaskForDonationAsync(response.Id, cancellationToken);
        return CreatedAtAction(nameof(GetDonation), new { id = response.Id }, response);
    }

    /// <summary>Lists the authenticated donor's donations without private contact or location fields.</summary>
    [Authorize(Policy = "RescueLinkDonor")]
    [HttpGet("donations/me")]
    [ProducesResponseType(typeof(IReadOnlyList<DonationResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<DonationResponse>>> GetMyDonations(CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await donations.GetMyDonationsAsync(actorId, cancellationToken));
    }

    /// <summary>Retrieves a donation for its donor or an authorized shared administrator.</summary>
    [Authorize]
    [HttpGet("donations/{id:guid}", Name = nameof(GetDonation))]
    [ProducesResponseType(typeof(DonationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DonationResponse>> GetDonation([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await donations.GetDonationByIdAsync(id, actorId, cancellationToken));
    }

    /// <summary>Updates or withdraws an owned pending donation.</summary>
    [Authorize(Policy = "RescueLinkDonor")]
    [HttpPatch("donations/{id:guid}")]
    [ProducesResponseType(typeof(DonationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DonationResponse>> UpdateDonation(
        [FromRoute] Guid id, [FromBody] UpdateDonationRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await donations.UpdateOrWithdrawDonationAsync(id, actorId, request, cancellationToken));
    }

    /// <summary>Lists donations for a shared administrator's review.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpGet("admin/donations")]
    [ProducesResponseType(typeof(IReadOnlyList<DonationResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<DonationResponse>>> AdminListDonations(
        [FromQuery] DonationStatus? status, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await donations.AdminListDonationsAsync(status, actorId, cancellationToken));
    }

    /// <summary>Accepts or rejects a pending donation. Acceptance does not add inventory.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPatch("admin/donations/{id:guid}/review")]
    [ProducesResponseType(typeof(DonationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DonationResponse>> AdminReviewDonation(
        [FromRoute] Guid id, [FromBody] ReviewDonationRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await donations.AdminReviewDonationAsync(id, actorId, request, cancellationToken));
    }

    private Guid? TryGetActorId()
    {
        var subjects = User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        return subjects is { Length: 1 } && Guid.TryParse(subjects[0].Value, out var actorId) && actorId != Guid.Empty
            ? actorId
            : null;
    }
}

/// <summary>Maps donation domain failures to the existing HTTP status conventions.</summary>
public sealed class DonationApiExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["donation"] = [validation.Message] })),
            ArgumentException argument => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["donation"] = [argument.Message] })),
            KeyNotFoundException => Problem(StatusCodes.Status404NotFound, "The donation was not found."),
            UnauthorizedAccessException => new ForbidResult(),
            DbUpdateConcurrencyException => Problem(StatusCodes.Status409Conflict, "The donation changed concurrently. Reload and try again."),
            InvalidOperationException => Problem(StatusCodes.Status409Conflict, context.Exception.Message),
            _ => null
        };
        context.ExceptionHandled = context.Result is not null;
    }

    private static ObjectResult Problem(int status, string title) =>
        new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

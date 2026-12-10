using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Delivery routes remain undiscoverable in production until the delivery schema and required
/// trusted volunteer, hub-staff, and receiving integrations are approved. The isolated test host
/// opts this controller into MVC discovery explicitly.
/// </summary>
[ApiController]
[Route("api/rescuelink")]
[DeliveryApiException]
public sealed class DeliveriesController(IDeliveryService deliveries) : ControllerBase
{
    /// <summary>Creates a delivery after SharedAdmin authorization and trusted route validation.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/deliveries")]
    [ProducesResponseType(typeof(DeliveryResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> CreateDelivery(
        [FromBody] CreateDeliveryRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        var response = await deliveries.AdminCreateDeliveryAsync(request, actorId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>Lists deliveries assigned to the authenticated donor or supported actor.</summary>
    [Authorize]
    [HttpGet("deliveries/me")]
    [ProducesResponseType(typeof(IReadOnlyList<DeliveryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<IReadOnlyList<DeliveryResponse>>> GetMyDeliveries(CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.GetMyDeliveriesAsync(actorId, cancellationToken));
    }

    /// <summary>Retrieves a delivery for an authorized administrator, donation owner, or assigned actor.</summary>
    [Authorize]
    [HttpGet("deliveries/{id:guid}")]
    [ProducesResponseType(typeof(DeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> GetDelivery([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.GetDeliveryByIdAsync(id, actorId, cancellationToken));
    }

    /// <summary>Accepts or rejects the authenticated actor's pending assignment.</summary>
    [Authorize]
    [HttpPatch("deliveries/{id:guid}/acceptance")]
    [ProducesResponseType(typeof(DeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> RespondToAssignment(
        [FromRoute] Guid id, [FromBody] DeliveryAcceptanceRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.RespondToAssignmentAsync(id, request, actorId, cancellationToken));
    }

    /// <summary>Records pickup quantities after accepted assignment and route verification.</summary>
    [Authorize]
    [HttpPatch("deliveries/{id:guid}/pickup")]
    [ProducesResponseType(typeof(DeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> ConfirmPickup(
        [FromRoute] Guid id, [FromBody] DeliveryPickupRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.ConfirmPickupAsync(id, request, actorId, cancellationToken));
    }

    [Authorize(Policy = "RescueLinkDonor")]
    [HttpPost("deliveries/{id:guid}/pickup/credential")]
    public async Task<ActionResult<PickupCredentialResponse>> IssuePickupCredential(
        [FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.IssuePickupCredentialAsync(id, actorId, cancellationToken));
    }

    [Authorize(Policy = "RescueLinkVolunteer")]
    [HttpPost("deliveries/{id:guid}/pickup/verify")]
    public async Task<ActionResult<DeliveryResponse>> VerifyPickupCredential(
        [FromRoute] Guid id, [FromBody] VerifyPickupCredentialRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.VerifyPickupCredentialAsync(id, request, actorId, cancellationToken));
    }

    /// <summary>Advances only the status transitions allowed by delivery workflow rules.</summary>
    [Authorize]
    [HttpPatch("deliveries/{id:guid}/status")]
    [ProducesResponseType(typeof(DeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> UpdateStatus(
        [FromRoute] Guid id, [FromBody] UpdateDeliveryStatusRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.UpdateDeliveryStatusAsync(id, request, actorId, cancellationToken));
    }

    /// <summary>
    /// Receipt is unavailable until a trusted destination receiver and atomic stock settlement are
    /// integrated. This action always returns a non-success response while those dependencies are absent.
    /// </summary>
    [Authorize]
    [HttpPost("deliveries/{id:guid}/confirmation")]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status501NotImplemented)]
    public async Task<ActionResult<DeliveryResponse>> ConfirmReceipt(
        [FromRoute] Guid id, [FromBody] ConfirmDeliveryRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await deliveries.ConfirmDeliveryReceiptAsync(id, request, actorId, cancellationToken));
    }

    private Guid? TryGetActorId()
    {
        var subjects = User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        return subjects is { Length: 1 } && Guid.TryParse(subjects[0].Value, out var actorId) && actorId != Guid.Empty
            ? actorId : null;
    }
}

/// <summary>Maps expected delivery domain failures to the API's HTTP response conventions.</summary>
public sealed class DeliveryApiExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            NotSupportedException => Problem(StatusCodes.Status501NotImplemented,
                "This delivery operation is unavailable until its required authorization and settlement dependencies are integrated."),
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["delivery"] = [validation.Message] })),
            ArgumentException argument => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["delivery"] = [argument.Message] })),
            KeyNotFoundException => Problem(StatusCodes.Status404NotFound, "The delivery or required source record was not found."),
            UnauthorizedAccessException => new ForbidResult(),
            DbUpdateConcurrencyException => Problem(StatusCodes.Status409Conflict, "The delivery changed concurrently. Reload and try again."),
            InvalidOperationException => Problem(StatusCodes.Status409Conflict, context.Exception.Message),
            _ => null
        };
        context.ExceptionHandled = context.Result is not null;
    }

    private static ObjectResult Problem(int status, string title) =>
        new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

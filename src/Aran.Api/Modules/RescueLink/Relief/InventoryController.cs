using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Inventory routes use the shared RescueLink administration policy. Production discovery stays
/// disabled until the approved schema is deployed; isolated API tests opt in explicitly.
/// </summary>
[NonController]
[ApiController]
[Route("api/rescuelink")]
[InventoryApiException]
public sealed class InventoryController(IInventoryService inventory) : ControllerBase
{
    /// <summary>Lists active hubs without exposing their private addresses, contacts, or coordinates.</summary>
    [HttpGet("hubs")]
    [ProducesResponseType(typeof(IReadOnlyList<ReliefHubResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<IReadOnlyList<ReliefHubResponse>>> ListHubs(CancellationToken cancellationToken) =>
        Ok(await inventory.ListReliefHubsAsync(cancellationToken));

    /// <summary>Creates a hub. Requires a verified authenticated SharedAdmin.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/hubs")]
    [ProducesResponseType(typeof(ReliefHubResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReliefHubResponse>> CreateHub(
        [FromBody] CreateReliefHubRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        var response = await inventory.AdminCreateReliefHubAsync(request, actorId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>Replaces a hub. Requires SharedAdmin authorization and stale-write protection.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPut("admin/hubs/{id:guid}")]
    [ProducesResponseType(typeof(ReliefHubResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReliefHubResponse>> UpdateHub(
        [FromRoute] Guid id, [FromBody] UpdateReliefHubRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await inventory.AdminUpdateReliefHubAsync(id, request, actorId, cancellationToken));
    }

    /// <summary>Reads inventory for a hub. Requires SharedAdmin authorization.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpGet("admin/hubs/{id:guid}/inventory")]
    [ProducesResponseType(typeof(IReadOnlyList<InventoryItemResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<InventoryItemResponse>>> GetHubInventory(
        [FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        return Ok(await inventory.AdminGetHubInventoryAsync(id, actorId, cancellationToken));
    }

    /// <summary>Records a verified physical receipt. Donation acceptance alone does not increase stock.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/inventory/receipts")]
    [ProducesResponseType(typeof(InventoryReceiptResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryReceiptResponse>> RecordReceipt(
        [FromBody] CreateInventoryReceiptRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        var response = await inventory.AdminRecordPhysicalReceiptAsync(request, actorId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>Allocates stock to a server-verified approved request using atomic stock persistence.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/inventory/allocations")]
    [ProducesResponseType(typeof(InventoryAllocationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryAllocationResponse>> AllocateInventory(
        [FromBody] CreateInventoryAllocationRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        var response = await inventory.AdminAllocateInventoryAsync(request, actorId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>Creates a pending transfer record. Pending transfers do not move stock.</summary>
    [Authorize(Policy = "SharedAdmin")]
    [HttpPost("admin/inventory/transfers")]
    [ProducesResponseType(typeof(InventoryTransferResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryTransferResponse>> InitiateTransfer(
        [FromBody] CreateInventoryTransferRequest request, CancellationToken cancellationToken)
    {
        if (TryGetActorId() is not Guid actorId) return Unauthorized();
        var response = await inventory.AdminInitiateInventoryTransferAsync(request, actorId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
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

/// <summary>Maps inventory application failures to the shared HTTP response conventions.</summary>
public sealed class InventoryApiExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["inventory"] = [validation.Message] })),
            ArgumentException argument => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["inventory"] = [argument.Message] })),
            KeyNotFoundException => Problem(StatusCodes.Status404NotFound, "The requested inventory resource was not found."),
            UnauthorizedAccessException => new ForbidResult(),
            DbUpdateConcurrencyException => Problem(StatusCodes.Status409Conflict, "Inventory changed concurrently. Reload and try again."),
            InvalidOperationException => Problem(StatusCodes.Status409Conflict, context.Exception.Message),
            _ => null
        };
        context.ExceptionHandled = context.Result is not null;
    }

    private static ObjectResult Problem(int status, string title) =>
        new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

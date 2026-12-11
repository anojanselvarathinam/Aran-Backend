using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>Approved-volunteer endpoints: presence, nearby tasks and the pickup-to-delivery flow.</summary>
/// <remarks>Pickup code verification uses POST /api/rescuelink/deliveries/{id}/pickup/verify.</remarks>
[ApiController]
[Route("api/rescuelink/volunteer")]
[Authorize(Policy = "RescueLinkVolunteer")]
[DeliveryApiException]
public sealed class VolunteersController(VolunteerTaskService tasks) : ControllerBase
{
    [HttpGet("presence")]
    public async Task<ActionResult<VolunteerPresenceResponse>> GetPresence(CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.GetPresenceAsync(me, ct)) : Unauthorized();

    [HttpPut("presence")]
    public async Task<ActionResult<VolunteerPresenceResponse>> SetPresence([FromBody] VolunteerPresenceRequest request, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.SetPresenceAsync(me, request, ct)) : Unauthorized();

    [HttpGet("tasks/open")]
    public async Task<ActionResult<IReadOnlyList<VolunteerTaskResponse>>> OpenTasks(
        [FromQuery] double? latitude, [FromQuery] double? longitude, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.GetOpenTasksAsync(me, latitude, longitude, ct)) : Unauthorized();

    [HttpGet("tasks/me")]
    public async Task<ActionResult<VolunteerMyTasksResponse>> MyTasks(CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.GetMyTasksAsync(me, ct)) : Unauthorized();

    [HttpGet("tasks/{id:guid}")]
    public async Task<ActionResult<VolunteerTaskResponse>> Task(Guid id, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.GetTaskAsync(me, id, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/accept")]
    public async Task<ActionResult<VolunteerTaskResponse>> Accept(Guid id, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.AcceptAsync(me, id, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/release")]
    public async Task<ActionResult<VolunteerTaskResponse>> Release(Guid id, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.ReleaseAsync(me, id, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/arrived-pickup")]
    public async Task<ActionResult<VolunteerTaskResponse>> ArrivedPickup(Guid id, [FromBody] VolunteerLocationRequest location, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.ArrivedAtPickupAsync(me, id, location, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/start-delivery")]
    public async Task<ActionResult<VolunteerTaskResponse>> StartDelivery(Guid id, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.StartDeliveryAsync(me, id, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/arrived-destination")]
    public async Task<ActionResult<VolunteerTaskResponse>> ArrivedDestination(Guid id, [FromBody] VolunteerLocationRequest location, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.ArrivedAtDestinationAsync(me, id, location, ct)) : Unauthorized();

    [HttpPost("tasks/{id:guid}/deliver")]
    public async Task<ActionResult<VolunteerTaskResponse>> Deliver(Guid id, [FromBody] VolunteerDeliverRequest request, CancellationToken ct)
        => Actor() is Guid me ? Ok(await tasks.DeliverAsync(me, id, request, ct)) : Unauthorized();

    private Guid? Actor() => VolunteerActor.From(User);
}

/// <summary>Donor and recipient sides of a volunteer task, and the relief needs a donor can give to.</summary>
[ApiController]
[Route("api/rescuelink")]
[Authorize]
[DeliveryApiException]
public sealed class VolunteerTaskPartiesController(VolunteerTaskService tasks) : ControllerBase
{
    [HttpGet("relief-needs")]
    public async Task<ActionResult<IReadOnlyList<ReliefNeedResponse>>> ReliefNeeds(CancellationToken ct)
        => Ok(await tasks.GetReliefNeedsAsync(ct));

    [Authorize(Policy = "RescueLinkDonor")]
    [HttpGet("donations/{id:guid}/volunteer-task")]
    public async Task<ActionResult<RecipientDeliveryStatusResponse>> DonationTask(Guid id, CancellationToken ct)
    {
        if (VolunteerActor.From(User) is not Guid me) return Unauthorized();
        var status = await tasks.GetDonationTaskAsync(me, id, ct);
        return status is null ? NoContent() : Ok(status);
    }

    [HttpGet("relief-requests/{id:guid}/delivery")]
    public async Task<ActionResult<RecipientDeliveryStatusResponse>> RecipientDelivery(Guid id, CancellationToken ct)
    {
        if (VolunteerActor.From(User) is not Guid me) return Unauthorized();
        var status = await tasks.GetRecipientDeliveryAsync(me, id, ct);
        return status is null ? NoContent() : Ok(status);
    }

    [HttpPost("relief-requests/{id:guid}/delivery-code")]
    public async Task<ActionResult<RecipientDeliveryCodeResponse>> DeliveryCode(Guid id, CancellationToken ct)
        => VolunteerActor.From(User) is Guid me ? Ok(await tasks.IssueDeliveryCodeAsync(me, id, ct)) : Unauthorized();
}

internal static class VolunteerActor
{
    public static Guid? From(System.Security.Claims.ClaimsPrincipal user)
    {
        var subjects = user.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        return subjects is { Length: 1 } && Guid.TryParse(subjects[0].Value, out var id) && id != Guid.Empty ? id : null;
    }
}

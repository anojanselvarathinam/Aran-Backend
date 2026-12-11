using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>
/// Read-only administrator monitoring of volunteers and volunteer collection tasks.
/// Assignment stays volunteer self-selection; there are no admin assign, release or cancel endpoints.
/// </summary>
[ApiController]
[Route("api/rescuelink/admin")]
[Authorize(Policy = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminVolunteersController(AdminVolunteerReadService volunteers) : ControllerBase
{
    [HttpGet("volunteers")]
    [ProducesResponseType(typeof(AdminVolunteerPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminVolunteerPage>> Volunteers([FromQuery] AdminVolunteerQuery query, CancellationToken ct)
        => Ok(await volunteers.GetVolunteersAsync(query, ct));

    [HttpGet("volunteer-tasks")]
    [ProducesResponseType(typeof(AdminVolunteerTaskPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminVolunteerTaskPage>> Tasks([FromQuery] AdminVolunteerTaskQuery query, CancellationToken ct)
        => Ok(await volunteers.GetTasksAsync(query, ct));

    [HttpGet("volunteer-tasks/{id:guid}")]
    [ProducesResponseType(typeof(AdminVolunteerTaskDetail), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminVolunteerTaskDetail>> Task(Guid id, CancellationToken ct)
        => await volunteers.GetTaskAsync(id, ct) is { } task
            ? Ok(task)
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "Volunteer task was not found.");
}

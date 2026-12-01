using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/jobs"), Authorize, JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class JobsController(IJobService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<JobPage>> List(int page = 1, int pageSize = 20,
        string? status = null, CancellationToken ct = default)
        => Ok(await service.ListAsync(page, pageSize, status, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobResponse>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, ct));

    [HttpPatch("{id:guid}/start"), Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<JobResponse>> Start(Guid id, CancellationToken ct)
        => Ok(await service.StartAsync(id, ct));

    [HttpPatch("{id:guid}/start/accept"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<JobResponse>> AcceptStart(Guid id,
        [FromBody] StartWorkDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideStartAsync(id, request.RequestId, true, null, ct));

    [HttpPatch("{id:guid}/start/reject"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<JobResponse>> RejectStart(Guid id,
        [FromBody] StartWorkDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideStartAsync(id, request.RequestId, false, request.Reason, ct));

    [HttpGet("{id:guid}/start/requests")]
    public async Task<ActionResult<StartWorkRequestResponse[]>> StartRequests(Guid id, CancellationToken ct)
        => Ok(await service.StartRequestsAsync(id, ct));

    [HttpPatch("{id:guid}/complete"), Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<JobResponse>> Complete(Guid id, CancellationToken ct)
        => Ok(await service.CompleteAsync(id, ct));

    [HttpPatch("{id:guid}/confirm"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<JobResponse>> Confirm(Guid id, CancellationToken ct)
        => Ok(await service.ConfirmAsync(id, ct));

    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<JobHistoryResponse[]>> History(Guid id, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.HistoryAsync(id, page, pageSize, ct));
}

public sealed class JobExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var error = context.Exception;
        var status = error switch
        {
            JobProblem problem => problem.Status,
            DbUpdateConcurrencyException => 409,
            DbUpdateException => 409,
            PostgresException { SqlState: "40001" or "40P01" or "23505" } => 409,
            _ => 0
        };
        if (status == 0) return;
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.Result = new ObjectResult(new ProblemDetails { Status = status,
            Title = status switch { 404 => "Job not found.", 403 => "Job access denied.",
                409 => "Job conflict.", _ => "Invalid job request." },
            Detail = error is JobProblem ? error.Message : null }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

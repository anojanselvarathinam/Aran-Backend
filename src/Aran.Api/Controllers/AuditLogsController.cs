using System.Data.Common;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/admin/audit-logs")]
[Authorize(Policy = "SharedAdmin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[AuditLogDatabaseException]
public sealed class AuditLogsController(IAuditLogReader reader) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AuditLogPage>> Get([FromQuery] AuditLogQuery query, CancellationToken cancellationToken)
        => Ok(await reader.GetAsync(query, cancellationToken));

    [HttpGet("{id}")]
    public async Task<ActionResult<AuditLogResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            ModelState.AddModelError(nameof(id), "Audit ID must be a non-empty UUID.");
            return ValidationProblem(ModelState);
        }
        var entry = await reader.GetByIdAsync(id, cancellationToken);
        return entry is null ? NotFound() : Ok(entry);
    }
}

// Scoped to this module because the shared exception middleware is currently a placeholder.
public sealed class AuditLogDatabaseExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is UnauthorizedAccessException)
        {
            context.Result = new ForbidResult();
            context.ExceptionHandled = true;
            return;
        }
        for (Exception? error = context.Exception; error is not null; error = error.InnerException)
        {
            if (error is not DbException && error is not TimeoutException) continue;
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Audit history is temporarily unavailable."
            }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            context.ExceptionHandled = true;
            return;
        }
    }
}

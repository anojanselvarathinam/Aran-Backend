using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Npgsql;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

[ApiController, Route("api/services"), ServiceCatalogException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ServicesController(IServiceCatalog catalog) : ControllerBase
{
    [HttpGet, AllowAnonymous]
    public async Task<ActionResult<ServiceResponse[]>> List([FromQuery] Guid? categoryId = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await catalog.ListAsync(categoryId, page, pageSize, ct));

    [HttpGet("{id:guid}"), AllowAnonymous]
    public async Task<ActionResult<ServiceResponse>> Get(Guid id, CancellationToken ct)
        => Ok(await catalog.GetAsync(id, ct));

    [HttpPost, Authorize(Policy = "SharedAdmin")]
    [ProducesResponseType<ServiceResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ServiceResponse>> Create(SaveServiceRequest request, CancellationToken ct)
    {
        var service = await catalog.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = service.ServiceId }, service);
    }

    [HttpPut("{id:guid}"), Authorize(Policy = "SharedAdmin")]
    public async Task<ActionResult<ServiceResponse>> Update(Guid id, SaveServiceRequest request, CancellationToken ct)
        => Ok(await catalog.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}"), Authorize(Policy = "SharedAdmin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await catalog.DeactivateAsync(id, ct);
        return NoContent();
    }
}

// Module-local errors: no changes to other modules' response contracts.
public sealed class ServiceCatalogExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var status = context.Exception switch
        {
            UnauthorizedAccessException => 403,
            ValidationException => 400,
            ServiceCatalogNotFoundException => 404,
            ServiceCatalogConflictException => 409,
            Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException => 409,
            _ => 0
        };
        for (Exception? e = context.Exception; status == 0 && e is not null; e = e.InnerException)
        {
            if (e is PostgresException { SqlState: "23505" or "23503" or "40001" or "40P01" }) status = 409;
            else if (e is DbException or TimeoutException) status = 503;
        }
        // DbUpdateException wraps the PostgreSQL error; inspect it before the general fallback.
        if (status == 0) return;
        var title = status switch { 400 => "Invalid service request.", 403 => "Current role and account eligibility required.",
            404 => "Service, category or registration not found.", 409 => "Service request conflicts with current state. Refresh and retry.",
            _ => "Services are temporarily unavailable." };
        context.Result = new ObjectResult(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

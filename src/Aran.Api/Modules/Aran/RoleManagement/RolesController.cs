using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Npgsql;

namespace Aran.Api.Controllers;

[ApiController, Authorize]
[Route("api/roles")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleManagementException]
public sealed class RolesController(IRoleCatalog roles) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<RoleResponse[]>> Get(CancellationToken cancellationToken)
        => Ok(await roles.GetAsync(cancellationToken));

    // Self-activation of the RescueLink Donor role. The client must refresh its
    // access token afterwards so the new role is included in its claims.
    [HttpPost("donor/activate")]
    public async Task<ActionResult<AssignedRoleResponse>> ActivateDonor(
        [FromServices] IDonorSelfActivation donor, CancellationToken cancellationToken)
        => Ok(await donor.ActivateDonorAsync(cancellationToken));
}

public sealed class RoleManagementExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            UnauthorizedAccessException => new ForbidResult(),
            RoleManagementNotFoundException => new NotFoundResult(),
            RoleManagementConflictException conflict => Problem(409, conflict.Message),
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["role"] = [validation.Message] })),
            _ => DatabaseError(context.Exception)
        };
        context.ExceptionHandled = context.Result is not null;
    }

    private static IActionResult? DatabaseError(Exception exception)
    {
        for (Exception? error = exception; error is not null; error = error.InnerException)
        {
            // PostgreSQL serializable transactions may reject a concurrent decision at
            // statement or commit time. Clients must reload rather than silently retry it.
            if (error is PostgresException { SqlState: "40001" or "40P01" })
                return Problem(409, "A concurrent change prevented this operation. Reload and try again.");
            if (error is DbException || error is TimeoutException)
                return Problem(503, "Role management is temporarily unavailable.");
        }
        return null;
    }

    private static ObjectResult Problem(int status, string title)
        => new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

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
}

[ApiController, Authorize(Policy = "SharedAdmin")]
[Route("api/admin/users/{userId}/roles")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleManagementException]
public sealed class AdminRolesController(IRoleManagementService roles) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AssignedRoleResponse[]>> Get(Guid userId, CancellationToken cancellationToken)
        => Ok(await roles.GetAsync(userId, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<AssignedRoleResponse>> Assign(Guid userId, AssignRoleRequest request, CancellationToken cancellationToken)
    {
        var result = await roles.AssignAsync(userId, request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { userId }, result);
    }

    [HttpDelete("{roleId}")]
    public async Task<IActionResult> Remove(Guid userId, Guid roleId, CancellationToken cancellationToken)
    {
        await roles.RemoveAsync(userId, roleId, cancellationToken);
        // Fail closed even if a replacement service accidentally returns normally.
        return Conflict(new ProblemDetails { Status = 409, Title = "Role removal is unavailable." });
    }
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

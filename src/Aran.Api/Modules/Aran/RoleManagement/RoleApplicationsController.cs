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
[Route("api/role-applications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RoleApplicationException]
public sealed class RoleApplicationsController(IRoleApplicationService applications, ProviderIdentityService identity) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<RoleApplicationResponse>> Create(CreateRoleApplicationRequest request, CancellationToken cancellationToken)
    {
        var result = await applications.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = result.ApplicationId }, result);
    }

    [HttpGet("me")]
    public async Task<ActionResult<RoleApplicationPage<RoleApplicationResponse>>> Mine([FromQuery] RoleApplicationQuery query, CancellationToken cancellationToken)
        => Ok(await applications.GetMineAsync(query, cancellationToken));

    [HttpGet("provider-status")]
    public async Task<ActionResult<ProviderOnboardingStatus>> ProviderStatus(CancellationToken cancellationToken)
        => Ok(await applications.GetProviderStatusAsync(cancellationToken));

    [HttpGet("{id}")]
    public async Task<ActionResult<RoleApplicationResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await applications.GetMineAsync(id, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPatch("{id}/withdraw")]
    public async Task<ActionResult<RoleApplicationResponse>> Withdraw(Guid id, CancellationToken cancellationToken)
    {
        if (await Request.Body.ReadAsync(new byte[1], cancellationToken) != 0)
            return BadRequest(new ProblemDetails { Status = 400, Title = "Withdrawal does not accept a request body." });
        return Ok(await applications.WithdrawAsync(id, cancellationToken));
    }

    [HttpGet("{id:guid}/identity")]
    public Task<ProviderIdentityResponse> Identity(Guid id, CancellationToken cancellationToken)
        => identity.GetMineAsync(id, cancellationToken);

    [HttpPut("{id:guid}/identity/{side:regex(^(front|back|face)$)}")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(20 * 1024 * 1024 + 1024)]
    public Task<ProviderIdentityResponse> UploadIdentity(Guid id, string side, [FromForm] IFormFile file, CancellationToken cancellationToken)
        => identity.UploadAsync(id, side, file, cancellationToken);

    [HttpPost("{id:guid}/identity/submit")]
    public Task<ProviderIdentityResponse> SubmitIdentity(Guid id, CancellationToken cancellationToken)
        => identity.SubmitAsync(id, cancellationToken);
}

public sealed class RoleApplicationExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            UnauthorizedAccessException => new ForbidResult(),
            RoleApplicationNotFoundException => new NotFoundResult(),
            RoleApplicationConflictException conflict => Problem(409, conflict.Message),
            ProviderIdentityConflictException conflict => Problem(409, conflict.Message),
            ProviderIdentityNotFoundException => new NotFoundResult(),
            PrivateNicStorageUnavailableException => Problem(503, "Private NIC storage is unavailable."),
            ValidationException validation => new BadRequestObjectResult(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["application"] = [validation.Message] })),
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
                return Problem(503, "Role applications are temporarily unavailable.");
        }
        return null;
    }

    private static ObjectResult Problem(int status, string title)
        => new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}

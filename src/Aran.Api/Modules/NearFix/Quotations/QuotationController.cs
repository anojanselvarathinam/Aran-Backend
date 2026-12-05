using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Quotations;

[ApiController]
[Authorize]
[Route("api/nearfix/bookings/{bookingId:guid}/quotation")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[QuotationException]
public sealed class QuotationController(QuotationService service) : ControllerBase
{
    [HttpPost, Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<QuotationResponse>> Create(Guid bookingId,
        CreateQuotationRequest request, CancellationToken ct)
        => Ok(await service.CreateAsync(bookingId, request, ct));

    [HttpGet]
    public async Task<ActionResult<QuotationResponse>> Read(Guid bookingId, CancellationToken ct)
        => Ok(await service.ReadAsync(bookingId, ct));

    [HttpPatch("approve"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<QuotationResponse>> Approve(Guid bookingId, CancellationToken ct)
        => Ok(await service.DecideAsync(bookingId, true, null, ct));

    [HttpPatch("reject"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<QuotationResponse>> Reject(Guid bookingId,
        QuotationDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideAsync(bookingId, false, request.Reason, ct));
}

public sealed class QuotationExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var status = context.Exception switch
        {
            QuotationProblem problem => problem.Status,
            DbUpdateConcurrencyException => StatusCodes.Status409Conflict,
            DbUpdateException => StatusCodes.Status409Conflict,
            _ => 0
        };
        if (status == 0) return;
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = status,
            Title = status switch
            {
                404 => "Quotation not found.",
                403 => "Quotation access denied.",
                409 => "Quotation conflict.",
                _ => "Invalid quotation request."
            },
            Detail = context.Exception is QuotationProblem quotationProblem
                ? quotationProblem.Message : null
        }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

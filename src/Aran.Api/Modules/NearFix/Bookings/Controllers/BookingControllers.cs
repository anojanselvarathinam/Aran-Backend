using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/bookings"), Authorize, BookingException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CustomerBookingsController(BookingService service) : ControllerBase
{
    [HttpPost, Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingResponse>> Create(BookingWriteRequest request, CancellationToken ct)
    {
        var result = await service.CreateAsync(request, ct);
        return Created($"/api/nearfix/bookings/{result.BookingId}", result);
    }

    [HttpGet, Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingPage>> List(int page = 1, int pageSize = 20,
        string? status = null, CancellationToken ct = default)
        => Ok(await service.ListAsync(false, page, pageSize, status, ct));

    [HttpGet("{id:guid}"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingResponse>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, false, ct));

    [HttpPut("{id:guid}"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingResponse>> Edit(Guid id, BookingWriteRequest request, CancellationToken ct)
        => Ok(await service.EditAsync(id, request, ct));

    [HttpPatch("{id:guid}/cancel")]
    public async Task<ActionResult<BookingResponse>> Cancel(Guid id, BookingCancellationRequest? request, CancellationToken ct)
        => Ok(await service.CancelAsync(id, request?.Reason, ct));

    [HttpPatch("{id:guid}/resend"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingResponse>> Resend(Guid id, CancellationToken ct)
        => Ok(await service.ResendAsync(id, ct));

    [HttpPost("{id:guid}/cancellation-requests"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<CancellationRequestResponse>> RequestCancellation(Guid id,
        BookingReasonRequest request, CancellationToken ct)
        => Ok(await service.RequestCancellationAsync(id, false, request.Reason, ct));

    [HttpGet("{id:guid}/cancellation-requests")]
    public async Task<ActionResult<CancellationRequestResponse[]>> CancellationRequests(Guid id, CancellationToken ct)
        => Ok(await service.CancellationRequestsAsync(id, ct));

    [HttpGet("dashboard"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<BookingDashboard>> Dashboard(CancellationToken ct)
        => Ok(await service.DashboardAsync(false, ct));

    [HttpPost("{id:guid}/messages")]
    public async Task<ActionResult<BookingMessageResponse>> Send(Guid id, BookingMessageRequest request, CancellationToken ct)
    {
        var result = await service.SendAsync(id, request.Content, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpGet("{id:guid}/messages")]
    public async Task<ActionResult<BookingMessageResponse[]>> Messages(Guid id, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.MessagesAsync(id, page, pageSize, ct));

    [HttpPatch("{id:guid}/messages/{messageId:guid}/read")]
    public async Task<ActionResult<BookingMessageResponse>> MarkRead(Guid id, Guid messageId, CancellationToken ct)
        => Ok(await service.MarkReadAsync(id, messageId, ct));

    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<BookingHistoryResponse[]>> History(Guid id, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.HistoryAsync(id, page, pageSize, ct));

    [HttpGet("{id:guid}/status")]
    public async Task<ActionResult<BookingStatusResponse>> Status(Guid id, CancellationToken ct)
        => Ok(await service.StatusAsync(id, ct));
}

[ApiController, Route("api/nearfix/provider/bookings"), Authorize(Policy = "NearFixServiceProvider"), BookingException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderBookingsController(BookingService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<BookingPage>> List(int page = 1, int pageSize = 20,
        string? status = null, CancellationToken ct = default)
        => Ok(await service.ListAsync(true, page, pageSize, status, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BookingResponse>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, true, ct));

    [HttpPatch("{id:guid}/accept")]
    public async Task<ActionResult<BookingResponse>> Accept(Guid id, CancellationToken ct)
        => Ok(await service.AcceptAsync(id, ct));

    [HttpPatch("{id:guid}/reject")]
    public async Task<ActionResult<BookingResponse>> Reject(Guid id, BookingReasonRequest request, CancellationToken ct)
        => Ok(await service.RejectAsync(id, request.Reason, ct));

    [HttpPatch("{id:guid}/cancel")]
    public async Task<ActionResult<BookingResponse>> Cancel(Guid id, BookingCancellationRequest request, CancellationToken ct)
        => Ok(await service.CancelAsync(id, request.Reason, ct));

    [HttpPost("{id:guid}/cancellation-requests")]
    public async Task<ActionResult<CancellationRequestResponse>> RequestCancellation(Guid id,
        BookingReasonRequest request, CancellationToken ct)
        => Ok(await service.RequestCancellationAsync(id, true, request.Reason, ct));

    [HttpGet("dashboard")]
    public async Task<ActionResult<BookingDashboard>> Dashboard(CancellationToken ct)
        => Ok(await service.DashboardAsync(true, ct));
}

public sealed class BookingExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var error = context.Exception;
        var status = error switch
        {
            BookingProblem problem => problem.Status,
            DbUpdateConcurrencyException => StatusCodes.Status409Conflict,
            DbUpdateException => StatusCodes.Status409Conflict,
            PostgresException { SqlState: "40001" or "23505" } => StatusCodes.Status409Conflict,
            _ => 0
        };
        if (status == 0) return;
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.Result = new ObjectResult(new ProblemDetails { Status = status,
            Title = status == 404 ? "Booking not found." : status == 503 ? "Booking state unavailable." :
                status == 409 ? "Booking conflict." : status == 403 ? "Booking access denied." : "Invalid booking request.",
            Detail = error is BookingProblem ? error.Message : null }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

[ApiController, Route("api/admin/nearfix/bookings"), Authorize(Policy = "SharedAdmin"), BookingException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminBookingCancellationController(BookingService service) : ControllerBase
{
    /// <summary>Admin cancels a Pending or Accepted booking (reason 3–1000 characters, shared with both parties).</summary>
    [HttpPatch("{id:guid}/cancel")]
    public async Task<ActionResult<BookingResponse>> Cancel(Guid id, BookingReasonRequest request, CancellationToken ct)
        => Ok(await service.AdminCancelAsync(id, request.Reason, ct));
}

[ApiController, Route("api/admin/nearfix/cancellation-requests"), Authorize(Policy = "SharedAdmin"), BookingException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminCancellationRequestsController(BookingService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CancellationRequestPage>> List(string? status = null, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
        => Ok(await service.AdminCancellationRequestsAsync(status, page, pageSize, ct));

    [HttpPatch("{id:guid}/approve")]
    public async Task<ActionResult<CancellationRequestResponse>> Approve(Guid id,
        CancellationDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideCancellationAsync(id, true, request.Note, ct));

    [HttpPatch("{id:guid}/reject")]
    public async Task<ActionResult<CancellationRequestResponse>> Reject(Guid id,
        CancellationDecisionRequest request, CancellationToken ct)
        => Ok(await service.DecideCancellationAsync(id, false, request.Note, ct));
}

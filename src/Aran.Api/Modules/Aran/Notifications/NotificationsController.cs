using System.Data.Common;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[NotificationException]
public sealed class NotificationsController(INotificationInbox inbox) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<NotificationPage>> Get([FromQuery] NotificationQuery query, CancellationToken cancellationToken)
        => Ok(await inbox.GetAsync(query, cancellationToken));

    [HttpGet("unread-count")]
    public async Task<ActionResult<NotificationUnreadCount>> UnreadCount(CancellationToken cancellationToken)
        => Ok(new NotificationUnreadCount(await inbox.GetUnreadCountAsync(cancellationToken)));

    [HttpPatch("{id}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            ModelState.AddModelError(nameof(id), "Notification ID must be a non-empty UUID.");
            return ValidationProblem(ModelState);
        }
        return await inbox.MarkReadAsync(id, cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPatch("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        await inbox.MarkAllReadAsync(cancellationToken);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> ClearAll(CancellationToken cancellationToken)
    {
        await inbox.ClearAllAsync(cancellationToken);
        return NoContent();
    }
}

// The shared exception middleware is a placeholder; keep handling local to Notifications.
public sealed class NotificationExceptionAttribute : ExceptionFilterAttribute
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
                Title = "Notifications are temporarily unavailable."
            }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            context.ExceptionHandled = true;
            return;
        }
    }
}

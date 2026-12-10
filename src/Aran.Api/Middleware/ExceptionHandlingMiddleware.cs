using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug("Request was cancelled by the client.");
        }
        catch (Exception exception)
        {
            // Keep exception messages and credentials out of responses and logs in every environment.
            logger.LogError("Unhandled request failure. Exception type: {ExceptionType}. Trace ID: {TraceId}.",
                exception.GetType().Name, context.TraceIdentifier);
            if (context.Response.HasStarted) throw;

            var (status, title, detail) = exception switch
            {
                UnauthorizedAccessException => (StatusCodes.Status401Unauthorized,
                    "Unauthorized", "Authentication is required."),
                ArgumentException => (StatusCodes.Status400BadRequest,
                    "Bad Request", "The request contains invalid arguments."),
                KeyNotFoundException => (StatusCodes.Status404NotFound,
                    "Not Found", "The requested resource was not found."),
                _ => (StatusCodes.Status500InternalServerError,
                    "An unexpected server error occurred.", "An unexpected error occurred.")
            };

            context.Response.Clear();
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Title = title,
                Status = status,
                Detail = detail,
                Instance = context.Request.Path
            }, options: null, contentType: "application/problem+json");
        }
    }
}

public static class ExceptionHandlingMiddlewareExtensions
{
    public static IApplicationBuilder UseAranExceptionHandling(this IApplicationBuilder app) =>
        app.UseMiddleware<ExceptionHandlingMiddleware>();
}

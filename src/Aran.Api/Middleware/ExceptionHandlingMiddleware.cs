using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IHostEnvironment environment)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteProblemAsync(context, ex);
        }
    }

    private async Task WriteProblemAsync(HttpContext context, Exception ex)
    {
        if (context.Response.HasStarted)
            throw ex;

        var (status, title, detail) = Map(ex);
        if (environment.IsDevelopment() && status >= 500)
            detail = $"{ex.GetType().Name}: {ex.Message}";

        context.Response.Clear();
        context.Response.ContentType = "application/problem+json";
        context.Response.StatusCode = status;

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(problem, JsonOptions));
    }

    private static (int Status, string Title, string Detail) Map(Exception ex) => ex switch
    {
        UnauthorizedAccessException => (
            StatusCodes.Status401Unauthorized,
            "Unauthorized",
            "Authentication is required."),
        ArgumentException arg => (
            StatusCodes.Status400BadRequest,
            "Bad Request",
            arg.Message),
        KeyNotFoundException => (
            StatusCodes.Status404NotFound,
            "Not Found",
            "The requested resource was not found."),
        _ => (
            (int)HttpStatusCode.InternalServerError,
            "Internal Server Error",
            "An unexpected error occurred.")
    };
}

public static class ExceptionHandlingMiddlewareExtensions
{
    public static IApplicationBuilder UseAranExceptionHandling(this IApplicationBuilder app) =>
        app.UseMiddleware<ExceptionHandlingMiddleware>();
}

using System.Data.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

[AttributeUsage(AttributeTargets.Class)]
public sealed class ServiceCategoryDatabaseExceptionAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var databaseFailure = false;
        PostgresException? postgresException = null;
        // EF may wrap connection failures in an InvalidOperationException.
        // Inspect the chain so those failures receive the same safe response.
        for (Exception? exception = context.Exception; exception is not null; exception = exception.InnerException)
        {
            databaseFailure |= exception is DbUpdateException or DbException;
            postgresException ??= exception as PostgresException;
        }

        if (!databaseFailure)
        {
            return;
        }

        var duplicateName = postgresException is
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ux_service_categories_name"
        };

        var status = duplicateName
            ? StatusCodes.Status409Conflict
            : StatusCodes.Status503ServiceUnavailable;

        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = status,
            Title = duplicateName
                ? "A service category with this name already exists."
                : "Service categories are temporarily unavailable."
        })
        {
            StatusCode = status
        };
        context.ExceptionHandled = true;
    }
}

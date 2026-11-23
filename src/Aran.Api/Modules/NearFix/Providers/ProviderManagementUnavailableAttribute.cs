using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Modules.NearFix.Providers;

// Fail closed until verified authentication, ownership, and role policies exist.
[AttributeUsage(AttributeTargets.Method)]
public sealed class ProviderManagementUnavailableAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "Provider management is unavailable.",
            Detail = "Provider authentication and authorization have not been configured."
        })
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable
        };
    }
}

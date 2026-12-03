using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

// Fail closed until the application's authentication scheme and administrator
// policy exist. Replace this guard with that verified policy before enabling writes.
[AttributeUsage(AttributeTargets.Method)]
public sealed class ServiceCategoryManagementUnavailableAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        context.Result = CreateResult();
    }

    internal static ObjectResult CreateResult() => new(new ProblemDetails
    {
        Status = StatusCodes.Status503ServiceUnavailable,
        Title = "Service category management is unavailable.",
        Detail = "Administrator authorization has not been configured."
    })
    {
        StatusCode = StatusCodes.Status503ServiceUnavailable
    };
}

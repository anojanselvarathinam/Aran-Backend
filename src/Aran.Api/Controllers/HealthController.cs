using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/health")]
public class HealthController : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "Healthy",
            service = "Aran Backend API"
        });
    }

    [Authorize(Policy = "SharedNormalUser")]
    [HttpGet("auth-test")]
    public IActionResult AuthTest()
    {
        return Ok(new { message = "JWT authorization successful" });
    }
}

public sealed class RemoveDevelopmentAuthTestEndpointConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        var healthController = application.Controllers
            .FirstOrDefault(controller => controller.ControllerName == "Health");

        if (healthController is null)
        {
            return;
        }

        var testAction = healthController.Actions
            .FirstOrDefault(action => action.ActionName == "AuthTest");

        if (testAction is not null)
        {
            healthController.Actions.Remove(testAction);
        }
    }
}

using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Modules.Assistant;

/// <summary>
/// Online (Gemini) endpoints for the NearFix and RescueLink chatbots.
/// Both chatbots keep working offline: any non-200 reply makes the app use its local engine.
/// </summary>
[ApiController]
[Route("api/assistant")]
[AllowAnonymous]
[EnableRateLimiting(AssistantServiceCollectionExtensions.RateLimitPolicy)]
public sealed class AssistantController(GeminiAssistantService assistant) : ControllerBase
{
    [HttpGet("health")]
    public IActionResult Health() => Ok(assistant.Health());

    [HttpPost("nearfix/chat")]
    [RequestSizeLimit(16 * 1024)]
    [Consumes("application/json")]
    public async Task<IActionResult> NearFixChat([FromBody] JsonElement payload, CancellationToken cancellationToken) =>
        ToResult(await assistant.NearFixChatAsync(payload, cancellationToken));

    [HttpPost("rescuelink/classify")]
    [RequestSizeLimit(512)]
    [Consumes("application/json")]
    public async Task<IActionResult> RescueLinkClassify([FromBody] JsonElement payload, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return ToResult(await assistant.RescueLinkClassifyAsync(payload, cancellationToken));
    }

    private static ContentResult ToResult(AssistantReply reply) => new()
    {
        StatusCode = reply.StatusCode,
        ContentType = "application/json",
        Content = reply.Body?.ToJsonString() ?? "{}"
    };
}

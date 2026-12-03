using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Inactive administrative route contracts for advisory request screening. Trusted evidence and
/// human review authorization are required; screening never rejects, suppresses, delays, or controls SOS processing.
/// </summary>
[NonController]
[Route("api/rescuelink")]
public sealed class ScreeningController : ControllerBase
{
    private const string DeferredMessage = "This endpoint is not currently available.";

    /// <summary>Analyzes a request using trusted evidence after administrative authorization.</summary>
    [HttpPost("admin/screening/{requestId:guid}/analyze")]
    [ProducesResponseType(typeof(ScreeningResultResponse), StatusCodes.Status501NotImplemented)]
    public IActionResult Analyze([FromRoute] Guid requestId, [FromBody] AnalyzeScreeningRequest request, CancellationToken cancellationToken) => Deferred();

    /// <summary>Lists records pending human review, including flagged and insufficient-information outcomes.</summary>
    [HttpGet("admin/screening/flagged")]
    [ProducesResponseType(typeof(IReadOnlyList<ScreeningResultResponse>), StatusCodes.Status501NotImplemented)]
    public IActionResult GetPendingReview(CancellationToken cancellationToken) => Deferred();

    /// <summary>Reviews screening results after administrative authorization and human assessment.</summary>
    [HttpPatch("admin/screening/{id:guid}/review")]
    [ProducesResponseType(typeof(ScreeningResultResponse), StatusCodes.Status501NotImplemented)]
    public IActionResult Review([FromRoute] Guid id, [FromBody] ReviewScreeningRequest request, CancellationToken cancellationToken) => Deferred();

    private ObjectResult Deferred() => StatusCode(StatusCodes.Status501NotImplemented, new { message = DeferredMessage });
}

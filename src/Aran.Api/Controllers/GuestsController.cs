using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Aran.Api.Controllers;

[ApiController]
[Route("api/guests")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestsController(GuestService guests, MobileSessionService mobile) : ControllerBase
{
    [HttpPost("session")]
    [AllowAnonymous]
    [EnableRateLimiting("registration")]
    [ProducesResponseType<GuestSessionResponse>(201)]
    public async Task<IActionResult> Create(GuestCreateRequest request, CancellationToken ct)
        => await RunCreate(async () => await guests.CreateAsync(request, ct));

    [HttpGet("me")]
    [Authorize(AuthenticationSchemes = GuestAuthenticationHandler.SchemeName)]
    [ProducesResponseType<GuestMeResponse>(200)]
    public Task<IActionResult> Me(CancellationToken ct) => Run(async () => await guests.RestoreAsync(Token, ct));

    [HttpGet("usage")]
    [Authorize(AuthenticationSchemes = GuestAuthenticationHandler.SchemeName)]
    [ProducesResponseType<GuestUsageResponse>(200)]
    public Task<IActionResult> Usage(CancellationToken ct) => Run(async () => (await guests.RestoreAsync(Token, ct)).Usage);

    [HttpPost("location")]
    [Authorize(AuthenticationSchemes = GuestAuthenticationHandler.SchemeName)]
    [ProducesResponseType<GuestLocationResponse>(200)]
    public Task<IActionResult> Location(GuestLocationRequest request, CancellationToken ct) =>
        Run(async () => await guests.SaveLocationAsync(Token, request, ct));

    [HttpPost("convert")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType<GuestConversionResponse>(200)]
    public Task<IActionResult> Convert(GuestConvertRequest request, CancellationToken ct) =>
        Run(async () => await guests.ConvertAsync(request.GuestToken, User, mobile, ct));

    private string Token => GuestAuthenticationHandler.ReadToken(Request);
    private async Task<IActionResult> RunCreate(Func<Task<GuestSessionResponse>> action)
    {
        try { return StatusCode(201, await action()); }
        catch (GuestRequestException error) { return Problem(statusCode: error.Status, title: error.Message); }
    }
    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try { return Ok(await action()); }
        catch (GuestRequestException error) { return Problem(statusCode: error.Status, title: error.Message); }
    }
}

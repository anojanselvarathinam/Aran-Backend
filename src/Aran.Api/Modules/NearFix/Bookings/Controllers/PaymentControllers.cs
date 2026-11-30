using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/nearfix/jobs/{id:guid}/payment"), Authorize, JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class JobPaymentController(PaymentService service) : ControllerBase
{
    [HttpGet, Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<PaymentView>> Read(Guid id, CancellationToken ct)
        => Ok(await service.ReadAsync(id, ct));

    [HttpGet("attempts"), Authorize(Policy = "SharedNormalUser")]
    public async Task<IActionResult> Attempts(Guid id, CancellationToken ct)
        => Ok(await service.CustomerHistoryAsync(id, ct));

    [HttpPost("cash"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<PaymentView>> Cash(Guid id, CancellationToken ct)
        => Ok(await service.CashAsync(id, ct));

    [HttpPatch("cash/confirm"), Authorize(Policy = "NearFixServiceProvider")]
    public async Task<ActionResult<PaymentView>> ConfirmCash(Guid id, CancellationToken ct)
        => Ok(await service.ConfirmCashAsync(id, ct));

    [HttpPost("card"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<PaymentView>> Card(Guid id, [FromBody] SimulatedCardRequest request,
        CancellationToken ct) => Ok(await service.CardAsync(id, request.Outcome, ct));

    [HttpPatch("card/{attemptId:guid}/simulate"), Authorize(Policy = "SharedNormalUser")]
    public async Task<ActionResult<PaymentView>> ResolveCard(Guid id, Guid attemptId,
        [FromBody] SimulatedCardRequest request, CancellationToken ct)
        => Ok(await service.ResolveCardAsync(id, attemptId, request.Outcome, ct));
}

public sealed record SimulatedCardRequest(string Outcome);

[ApiController, Route("api/nearfix/provider"), Authorize(Policy = "NearFixServiceProvider"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderFinanceController(PaymentService service) : ControllerBase
{
    [HttpGet("earnings")]
    public async Task<ActionResult<EarningsView>> Earnings(CancellationToken ct)
        => Ok(await service.EarningsAsync(ct));

    [HttpGet("earnings/history")]
    public async Task<IActionResult> History(CancellationToken ct)
        => Ok(await service.ProviderHistoryAsync(ct));

    [HttpGet("commission")]
    public async Task<IActionResult> Commission(CancellationToken ct)
        => Ok(new { Items = await service.CommissionHistoryAsync(ct),
            Allocations = await service.AllocationsAsync(ct) });

    [HttpGet("commission/history")]
    public async Task<IActionResult> CommissionHistory(CancellationToken ct)
        => Ok(await service.CommissionHistoryAsync(ct));
}

[ApiController, Route("api/admin/nearfix"), Authorize(Policy = "SharedAdmin"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminFinanceController(PaymentService service, AdminNearFixReadService admin) : ControllerBase
{
    [HttpGet("settings/commission")]
    public async Task<ActionResult<CommissionRates>> Rates(CancellationToken ct)
        => Ok(await service.RatesAsync(ct));

    [HttpPut("settings/commission")]
    public async Task<ActionResult<CommissionRates>> Update([FromBody] CommissionRateUpdate update,
        CancellationToken ct) => Ok(await service.UpdateRatesAsync(update, ct));

    [HttpGet("payments")]
    public async Task<IActionResult> Payments([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await admin.PaymentsAsync(query, ct));

    [HttpGet("commissions")]
    public async Task<IActionResult> Commissions([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await admin.CommissionsAsync(query, ct));

    [HttpGet("settings/commission/history")]
    public async Task<IActionResult> RateHistory(CancellationToken ct)
        => Ok(await service.RateHistoryAsync(ct));
}

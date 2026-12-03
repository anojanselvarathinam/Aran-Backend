using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

[ApiController, Route("api/admin/nearfix"), Authorize(Policy = "SharedAdmin"), JobException]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminNearFixReadController(AdminNearFixReadService service) : ControllerBase
{
    [HttpGet("dashboard/summary")]
    public async Task<IActionResult> Summary(CancellationToken ct) => Ok(await service.SummaryAsync(ct));

    [HttpGet("customers")]
    public async Task<IActionResult> Customers([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await service.CustomersAsync(query, ct));

    [HttpGet("customers/{id:guid}")]
    public async Task<IActionResult> Customer(Guid id, CancellationToken ct)
        => Ok(await service.CustomerAsync(id, ct));

    [HttpGet("providers")]
    public async Task<IActionResult> Providers([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await service.ProvidersAsync(query, ct));

    [HttpGet("providers/{id:guid}")]
    public async Task<IActionResult> Provider(Guid id, CancellationToken ct)
        => Ok(await service.ProviderDetailAsync(id, ct));

    [HttpGet("bookings")]
    public async Task<IActionResult> Bookings([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await service.BookingsAsync(query, ct));

    [HttpGet("bookings/{id:guid}")]
    public async Task<IActionResult> Booking(Guid id, CancellationToken ct)
        => Ok(await service.BookingAsync(id, ct));

    [HttpGet("bookings/{id:guid}/history")]
    public async Task<IActionResult> BookingHistory(Guid id, CancellationToken ct)
        => Ok(await service.BookingHistoryAsync(id, ct));

    [HttpGet("jobs")]
    public async Task<IActionResult> Jobs([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await service.JobsAsync(query, ct));

    [HttpGet("jobs/{id:guid}")]
    public async Task<IActionResult> Job(Guid id, CancellationToken ct)
        => Ok(await service.JobAsync(id, ct));

    [HttpGet("jobs/{id:guid}/history")]
    public async Task<IActionResult> JobHistory(Guid id, CancellationToken ct)
        => Ok(await service.JobHistoryAsync(id, ct));

    [HttpGet("commissions/outstanding")]
    public async Task<IActionResult> Outstanding([FromQuery] AdminQuery query, CancellationToken ct)
        => Ok(await service.OutstandingAsync(query, ct));

    [HttpGet("providers/{id:guid}/commission")]
    public async Task<IActionResult> ProviderCommission(Guid id, CancellationToken ct)
        => Ok(await service.ProviderFinanceAsync(id, ct));

    [HttpGet("providers/{id:guid}/earnings")]
    public async Task<IActionResult> ProviderEarnings(Guid id, CancellationToken ct)
        => Ok(await service.ProviderFinanceAsync(id, ct));

    [HttpGet("earnings")]
    public async Task<IActionResult> Earnings(CancellationToken ct)
        => Ok(await service.FinanceAsync(ct));

    [HttpGet("reports/bookings")]
    public async Task<IActionResult> BookingReport(DateOnly from, DateOnly toExclusive, CancellationToken ct)
        => Ok(await service.BookingReportAsync(from, toExclusive, ct));

    [HttpGet("reports/jobs")]
    public async Task<IActionResult> JobReport(DateOnly from, DateOnly toExclusive, CancellationToken ct)
        => Ok(await service.JobReportAsync(from, toExclusive, ct));

    [HttpGet("reports/finance")]
    public async Task<IActionResult> FinanceReport(DateOnly from, DateOnly toExclusive, CancellationToken ct)
        => Ok(await service.FinanceReportAsync(from, toExclusive, ct));
}

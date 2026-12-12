using System.Net;
using System.Net.Http.Json;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Quotations;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingHttpTests
{
    [Fact]
    public async Task SixJobRoutesEnforceJwtRolesOwnershipAndLifecycle()
    {
        using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/nearfix/jobs")).StatusCode);
        using var customer = Client(_customer, "normal_user", "shared");
        using var provider = Client(_providerUser, "service_provider", "nearfix");
        using var other = Client(_other, "normal_user", "shared");
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Jobs integration",
            CustomerLatitude = 0, CustomerLongitude = 0, PreferredAtUtc = DateTime.UtcNow.AddHours(30),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _labourPriceVersion
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        Assert.Equal(HttpStatusCode.OK, (await provider.PatchAsync($"/api/nearfix/provider/bookings/{booking.BookingId}/accept", null)).StatusCode);
        var jobs = (await customer.GetFromJsonAsync<JobPage>("/api/nearfix/jobs"))!;
        var job = Assert.Single(jobs.Items);
        using (var quoteDb = Db())
        {
            var now = DateTime.UtcNow;
            quoteDb.Quotations.Add(new Quotation
            {
                QuotationId = Guid.NewGuid(),
                BookingId = booking.BookingId,
                JobId = job.JobId,
                ProviderId = _provider,
                CustomerUserId = _customer,
                Status = QuotationStatuses.Approved,
                LabourTotalLkr = 5000m,
                MaterialsTotalLkr = 0m,
                InspectionTotalLkr = 0m,
                TravelTotalLkr = 0m,
                CustomerTotalLkr = 5000m,
                SubmittedByUserId = _providerUser,
                SubmittedAtUtc = now,
                UpdatedAtUtc = now,
                DecidedByUserId = _customer,
                DecidedAtUtc = now
            });
            // Work may only start after the customer confirmed the provider's arrival.
            quoteDb.ArrivalReports.Add(new ArrivalReport { ReportId = Guid.NewGuid(), JobId = job.JobId,
                Latitude = 6.9271, Longitude = 79.8612, ReportedAtUtc = now,
                Status = ArrivalStatuses.Confirmed, DecidedByUserId = _customer, DecidedAtUtc = now });
            (await quoteDb.Bookings.SingleAsync(x => x.BookingId == booking.BookingId)).ArrivalVerified = true;
            await quoteDb.SaveChangesAsync();
        }
        var path = $"/api/nearfix/jobs/{job.JobId}";
        Assert.Equal(JobStatuses.Pending, job.Status);
        Assert.Equal(job.JobId, Assert.Single((await provider.GetFromJsonAsync<JobPage>("/api/nearfix/jobs"))!.Items).JobId);
        Assert.Empty((await other.GetFromJsonAsync<JobPage>("/api/nearfix/jobs"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path + "/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsync(path + "/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PatchAsync(path + "/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PatchAsync(path + "/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await provider.PatchAsync(path + "/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PatchAsync(path + "/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await provider.PatchAsync(path + "/complete", null)).StatusCode);
        var started = await provider.PatchAsync(path + "/start", null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var requestId = (await started.Content.ReadFromJsonAsync<JobResponse>())!.ActiveStartRequestId!.Value;
        Assert.Equal(JobStatuses.Pending, (await customer.GetFromJsonAsync<JobResponse>(path))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await provider.PatchAsync(path + "/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await provider.PatchAsJsonAsync(path + "/start/accept",
            new StartWorkDecisionRequest { RequestId = requestId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsJsonAsync(path + "/start/accept",
            new StartWorkDecisionRequest { RequestId = requestId })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.PatchAsJsonAsync(path + "/start/accept",
            new StartWorkDecisionRequest { RequestId = requestId })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await provider.PatchAsync(path + "/complete", null)).StatusCode);
        var confirmed = await customer.PatchAsync(path + "/confirm", null);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Contains("no-store", confirmed.Headers.CacheControl?.ToString());
        Assert.Equal(JobStatuses.Completed, (await confirmed.Content.ReadFromJsonAsync<JobResponse>())!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PatchAsync(path + "/confirm", null)).StatusCode);
        Assert.Equal(4, (await customer.GetFromJsonAsync<JobHistoryResponse[]>(path + "/history"))!.Length);
        Assert.Equal(HttpStatusCode.OK, (await provider.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.GetAsync("/api/nearfix/jobs?pageSize=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.GetAsync("/api/nearfix/jobs?status=bogus")).StatusCode);
        using var db = Db();
        db.UserRoles.Remove(await db.UserRoles.SingleAsync(x => x.UserId == _customer));
        await db.SaveChangesAsync();
        // A cryptographically valid but stale JWT is insufficient without the persisted role.
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path + "/history")).StatusCode);
    }
}

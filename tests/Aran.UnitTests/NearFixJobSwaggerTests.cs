using System.Net;
using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Aran.UnitTests;

public sealed class NearFixJobSwaggerTests
{
    [Fact]
    public async Task OpenApiExposesJobApprovalActionsAndResponseContracts()
    {
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddControllers().AddApplicationPart(typeof(JobsController).Assembly);
                services.AddOpenApi();
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => { endpoints.MapControllers(); endpoints.MapOpenApi(); });
            })).StartAsync();
        using var response = await host.GetTestClient().GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = json.RootElement.GetProperty("paths");
        // 261 = 246 + 15 volunteer task routes (11 volunteer, 4 donor/recipient/relief-needs).
        // 274 = 270 + 4 Admin read routes (admin/shelters, admin/shelters/{id},
        // admin/disasters, admin/disasters/{id}).
        Assert.Equal(274, paths.EnumerateObject().Sum(x => x.Value.EnumerateObject().Count()));
        foreach (var (route, method) in new[]
        {
            ("disasters", "get"), ("disasters/{id}", "get"), ("preparedness", "get"),
            ("admin/disasters", "post"), ("admin/disasters/{id}", "put"), ("admin/disasters/{id}/status", "patch"),
            ("shelters", "get"), ("shelters/{id}", "get"), ("evacuation-guidance", "get"),
            ("admin/shelters", "post"), ("admin/shelters/{id}", "put"), ("admin/shelters/{id}/evacuation-guidance", "put"),
            ("relief-requests", "post"), ("relief-requests/me", "get"), ("relief-requests/{id}", "get"),
            ("relief-requests/{id}", "patch"), ("admin/relief-requests", "get"),
            ("admin/relief-requests/{id}/review", "patch"), ("admin/relief-requests/{id}/status", "patch"),
            ("admin/dashboard/summary", "get"), ("admin/reports/sos", "get"),
            ("admin/reports/relief", "get"), ("admin/reports/donations-deliveries", "get")
        })
            Assert.True(paths.GetProperty("/api/rescuelink/" + route).TryGetProperty(method, out _));
        foreach (var (route, method) in new[] { ("/api/role-applications/{id}/identity", "get"),
            ("/api/role-applications/{id}/identity/{side}", "put"), ("/api/role-applications/{id}/identity/submit", "post"),
            ("/api/admin/role-applications/{id}/identity", "get"), ("/api/admin/role-applications/{id}/identity/{side}", "get"),
            ("/api/admin/role-applications/{id}/identity/approve", "patch"),
            ("/api/admin/role-applications/{id}/identity/reject", "patch"),
            ("/api/admin/role-applications/{id}/identity/correction", "patch") })
            Assert.True(paths.GetProperty(route).TryGetProperty(method, out _));
        foreach (var (route, method) in new[] { ("session", "post"), ("me", "get"), ("usage", "get"), ("location", "post"), ("convert", "post") })
            Assert.True(paths.GetProperty("/api/guests/" + route).TryGetProperty(method, out _));
        foreach (var route in new[] { "forgot-password", "forgot-password/verify-otp", "forgot-password/resend-otp", "reset-password", "refresh" })
            Assert.True(paths.GetProperty("/api/auth/" + route).TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/role-applications/provider-status").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/admin/role-applications/{id}").TryGetProperty("get", out _));
        var quotation = "/api/nearfix/bookings/{bookingId}/quotation";
        Assert.True(paths.GetProperty(quotation).TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(quotation).TryGetProperty("post", out _));
        Assert.True(paths.GetProperty(quotation + "/approve").TryGetProperty("patch", out _));
        Assert.True(paths.GetProperty(quotation + "/reject").TryGetProperty("patch", out _));
        var expected = new[] { ("", "get"), ("/{id}", "get"), ("/{id}/start", "patch"),
            ("/{id}/start/accept", "patch"), ("/{id}/start/reject", "patch"),
            ("/{id}/start/requests", "get"), ("/{id}/complete", "patch"),
            ("/{id}/confirm", "patch"), ("/{id}/history", "get"),
            ("/{id}/arrival", "post"), ("/{id}/arrival", "get"),
            ("/{id}/arrival/confirm", "patch"), ("/{id}/arrival/dispute", "patch"),
            ("/{id}/navigation", "get"),
            ("/{id}/completion/reject", "patch"), ("/{id}/report-issue", "post") };
        Assert.Equal(24, paths.EnumerateObject().Count(x => x.Name.StartsWith("/api/nearfix/jobs", StringComparison.Ordinal)));
        foreach (var (suffix, method) in expected)
        {
            var action = paths.GetProperty("/api/nearfix/jobs" + suffix).GetProperty(method);
            Assert.True(action.GetProperty("responses").TryGetProperty("200", out _));
        }
        var admin = "/api/admin/nearfix/jobs/completion-review";
        Assert.True(paths.GetProperty(admin).TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(admin + "/{id}").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(admin + "/{id}/no-confirmation").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty(admin + "/{id}/review").TryGetProperty("patch", out _));
        Assert.True(paths.GetProperty(admin + "/{id}/case").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/admin/nearfix/jobs/{id}/resolve-dispute").TryGetProperty("patch", out _));
        var labourCharge = "/api/admin/nearfix/services/{id}/labour-charge";
        Assert.True(paths.GetProperty(labourCharge).TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(labourCharge).TryGetProperty("put", out _));
        Assert.True(paths.GetProperty(labourCharge + "/history").TryGetProperty("get", out _));
    }
}

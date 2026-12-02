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
        // Controller actions across NearFix/Auth/RescueLink plus the development OpenAPI document route.
        Assert.Equal(179, paths.EnumerateObject().Sum(x => x.Value.EnumerateObject().Count()));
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

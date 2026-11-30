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

public sealed class NearFixBookingSwaggerTests
{
    [Fact]
    public async Task OpenApiRegistersBookingAndProviderCancellationActions()
    {
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddControllers().AddApplicationPart(typeof(CustomerBookingsController).Assembly);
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
        var expected = new (string Path, string Method)[]
        {
            ("/api/nearfix/bookings", "post"), ("/api/nearfix/bookings", "get"),
            ("/api/nearfix/bookings/{id}", "get"), ("/api/nearfix/bookings/{id}", "put"),
            ("/api/nearfix/bookings/{id}/cancel", "patch"), ("/api/nearfix/bookings/dashboard", "get"),
            ("/api/nearfix/provider/bookings", "get"), ("/api/nearfix/provider/bookings/{id}", "get"),
            ("/api/nearfix/provider/bookings/{id}/accept", "patch"),
            ("/api/nearfix/provider/bookings/{id}/reject", "patch"),
            ("/api/nearfix/provider/bookings/{id}/cancel", "patch"),
            ("/api/nearfix/provider/bookings/dashboard", "get"),
            ("/api/nearfix/bookings/{id}/messages", "post"),
            ("/api/nearfix/bookings/{id}/messages", "get"),
            ("/api/nearfix/bookings/{id}/messages/{messageId}/read", "patch"),
            ("/api/nearfix/bookings/{id}/history", "get"),
            ("/api/nearfix/bookings/{id}/status", "get")
        };
        foreach (var (path, method) in expected)
            Assert.True(paths.TryGetProperty(path, out var methods) && methods.TryGetProperty(method, out _),
                $"Missing {method.ToUpperInvariant()} {path}");
    }
}

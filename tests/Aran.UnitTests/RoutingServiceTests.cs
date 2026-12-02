using System.Net;
using System.Text;
using Aran.Api.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed class RoutingServiceTests
{
    [Fact]
    public async Task Route_uses_longitude_latitude_and_parses_distance_duration_and_geometry()
    {
        string? body = null;
        string? authorization = null;
        var handler = new StubHandler((request, _) =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            authorization = request.Headers.GetValues("Authorization").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {"features":[{"geometry":{"type":"LineString","coordinates":[[80.1,9.6],[80.2,9.7]]},"properties":{"summary":{"distance":12345,"duration":456},"segments":[{"steps":[{"instruction":"Turn left","distance":10,"duration":4,"name":"Road","type":0,"maneuver":{"modifier":"left"}}]}]}}]}
                """, Encoding.UTF8, "application/geo+json")
            });
        });
        var service = Create(handler, new RoutingOptions { Enabled = true, ApiKey = "test-secret",
            DailyQuota = 1800, PerMinuteQuota = 35 });

        var result = await service.GetRouteAsync(new(9.6, 80.1), new(9.7, 80.2), Guid.NewGuid().ToString(), default);

        Assert.True(result.Available);
        Assert.Equal(12.345, result.DistanceKilometres);
        Assert.Equal(456, result.DurationSeconds);
        Assert.Equal("Turn left", Assert.Single(result.Instructions).Instruction);
        Assert.Contains("[80.1,9.6]", body);
        Assert.Equal("test-secret", authorization);
    }

    [Theory]
    [InlineData(false, null, "routing_disabled")]
    [InlineData(true, null, "credentials_missing")]
    public async Task Route_reports_configuration_unavailable(bool enabled, string? key, string failure)
    {
        var service = Create(new StubHandler((_, _) => throw new InvalidOperationException()),
            new RoutingOptions { Enabled = enabled, ApiKey = key });
        var result = await service.GetRouteAsync(new(0, 0), new(1, 1), Guid.NewGuid().ToString(), default);
        Assert.False(result.Available);
        Assert.Equal(failure, result.FailureCode);
    }

    [Fact]
    public async Task Route_rejects_invalid_coordinates_without_request()
    {
        var called = false;
        var service = Create(new StubHandler((_, _) => { called = true; throw new InvalidOperationException(); }),
            new RoutingOptions { Enabled = true, ApiKey = "test" });
        var result = await service.GetRouteAsync(new(91, 0), new(0, 0), Guid.NewGuid().ToString(), default);
        Assert.Equal("invalid_coordinates", result.FailureCode);
        Assert.False(called);
    }

    private static IRoutingService Create(HttpMessageHandler handler, RoutingOptions options)
        => new OpenRouteServiceClient(new HttpClient(handler), Options.Create(options), TimeProvider.System);

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}

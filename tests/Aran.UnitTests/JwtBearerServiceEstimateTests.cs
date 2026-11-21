using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string EstimateService = "Leak repair";

    [Theory]
    [InlineData("itemized")]
    [InlineData("zero")]
    [InlineData("unavailable")]
    [InlineData("overflow")]
    [InlineData("precision-loss")]
    [InlineData("exact-limit")]
    public async Task ServiceEstimate_ReturnsExactNonbindingResponseWithoutWriting(string scenario)
    {
        var categoryId = Guid.NewGuid();
        var booking = CompletedReviewFixture();
        var prices = scenario switch
        {
            "zero" => new ServiceEstimatePrices(0, 0, 0),
            "unavailable" => new ServiceEstimatePrices(1000.25m, null, 2000.10m),
            "overflow" => new ServiceEstimatePrices(decimal.MaxValue, 1m, 0m),
            "precision-loss" => new ServiceEstimatePrices(decimal.MaxValue - 1m, 0.01m, 0m),
            "exact-limit" => new ServiceEstimatePrices(decimal.MaxValue - 1m, 0.5m, 0.5m),
            _ => new ServiceEstimatePrices(1000.25m, 180m, 2000.10m)
        };
        var fixture = new EstimateFixture(new ServiceEstimateInput(ProfileInput(categoryId), prices));
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, estimateSource: fixture);
        await SeedDiscoveryCategoryAsync(host, categoryId, active: true);
        var review = await SeedUnrelatedReviewAsync(host);

        // The fixture supplies the amounts even when the caller adds price query parameters.
        using var response = await SendAsync(host, CreateToken(), EstimatePath(categoryId) +
            "&labor=1&inspectionFee=1&materialsOrParts=1&total=3&currency=USD");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var estimate = json.RootElement;
        Assert.Equal("LKR", estimate.GetProperty("currency").GetString());
        var actualFields = estimate.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);
        if (scenario is "unavailable" or "overflow" or "precision-loss")
        {
            Assert.Equal(new[] { "currency", "status" }, actualFields);
            Assert.Equal("PricingUnavailable", estimate.GetProperty("status").GetString());
        }
        else
        {
            Assert.Equal(new[] { "currency", "inspectionFee", "labor", "materialsOrParts", "status", "total" }, actualFields);
            Assert.Equal("NonbindingEstimate", estimate.GetProperty("status").GetString());
            Assert.Equal(prices.Labor!.Value, estimate.GetProperty("labor").GetDecimal());
            Assert.Equal(prices.InspectionFee!.Value, estimate.GetProperty("inspectionFee").GetDecimal());
            Assert.Equal(prices.MaterialsOrParts!.Value, estimate.GetProperty("materialsOrParts").GetDecimal());
            var expectedTotal = scenario switch
            {
                "zero" => 0m,
                "exact-limit" => decimal.MaxValue,
                _ => 3180.35m
            };
            Assert.Equal(expectedTotal, estimate.GetProperty("total").GetDecimal());
        }

        Assert.Equal(1, fixture.Reads);
        await AssertSummaryBookingUnchangedAsync(host, booking);
        Assert.Equal(review, Assert.Single(await ReadReviewsAsync(host)));
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var category = await context.ServiceCategories.AsNoTracking().SingleAsync();
        Assert.Equal((categoryId, "Fixture category", true), (category.Id, category.Name, category.IsActive));
        Assert.Equal(2, await context.Bookings.CountAsync());
    }

    [Theory]
    [InlineData("missing-token", HttpStatusCode.Unauthorized)]
    [InlineData("invalid-token", HttpStatusCode.Unauthorized)]
    [InlineData("provider", HttpStatusCode.Forbidden)]
    [InlineData("unmapped", HttpStatusCode.Forbidden)]
    public async Task ServiceEstimate_RequiresMappedCustomer(string scenario, HttpStatusCode expected)
    {
        var categoryId = Guid.NewGuid();
        BookingActor? actor = scenario switch
        {
            "provider" => new(Guid.NewGuid(), BookingActorRole.Provider),
            "unmapped" => null,
            _ => new(Guid.NewGuid(), BookingActorRole.Customer)
        };
        var fixture = new EstimateFixture(new ServiceEstimateInput(ProfileInput(categoryId), null));
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), estimateSource: fixture);
        var token = scenario == "missing-token" ? null : CreateToken(scenario == "invalid-token" ? "wrong-signature" : null);

        using var response = await SendAsync(host, token, EstimatePath(categoryId));
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
        Assert.Equal(0, fixture.Reads);
    }

    [Theory]
    [InlineData("serviceAreaKey=fixture-area&serviceLabel=Leak%20repair")]
    [InlineData("categoryId=invalid&serviceAreaKey=fixture-area&serviceLabel=Leak%20repair")]
    [InlineData("categoryId={id}&categoryId={id}&serviceAreaKey=fixture-area&serviceLabel=Leak%20repair")]
    [InlineData("categoryId={id}&serviceLabel=Leak%20repair")]
    [InlineData("categoryId={id}&serviceAreaKey=%20&serviceLabel=Leak%20repair")]
    [InlineData("categoryId={id}&serviceAreaKey=fixture-area&serviceAreaKey=other&serviceLabel=Leak%20repair")]
    [InlineData("categoryId={id}&serviceAreaKey=fixture-area")]
    [InlineData("categoryId={id}&serviceAreaKey=fixture-area&serviceLabel=%20")]
    [InlineData("categoryId={id}&serviceAreaKey=fixture-area&serviceLabel=Leak%20repair&serviceLabel=other")]
    public async Task ServiceEstimate_RejectsInvalidSelectors(string query)
    {
        var categoryId = Guid.NewGuid();
        var fixture = new EstimateFixture(new ServiceEstimateInput(ProfileInput(categoryId), null));
        await using var host = await CreateTestHostAsync(new RecordingLookup(
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), estimateSource: fixture);

        using var response = await SendAsync(host, CreateToken(),
            $"/api/nearfix/providers/{ProfileReference}/estimate?" + query.Replace("{id}", categoryId.ToString()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, fixture.Reads);
    }

    [Theory]
    [InlineData("unknown-reference", 1)]
    [InlineData("wrong-category", 1)]
    [InlineData("inactive-category", 0)]
    [InlineData("wrong-area", 1)]
    [InlineData("unsupported-service", 1)]
    public async Task ServiceEstimate_ConcealsIneligibleSelections(string scenario, int expectedReads)
    {
        var categoryId = Guid.NewGuid();
        var profile = ProfileInput(scenario == "wrong-category" ? Guid.NewGuid() : categoryId);
        var fixture = new EstimateFixture(new ServiceEstimateInput(profile, new ServiceEstimatePrices(1, 2, 3)));
        await using var host = await CreateTestHostAsync(new RecordingLookup(
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), estimateSource: fixture);
        await SeedDiscoveryCategoryAsync(host, categoryId, active: scenario != "inactive-category");
        var reference = scenario == "unknown-reference" ? "unknown" : ProfileReference;
        var area = scenario == "wrong-area" ? DiscoveryArea.ToUpperInvariant() : DiscoveryArea;
        var label = scenario == "unsupported-service" ? EstimateService.ToUpperInvariant() : EstimateService;

        using var response = await SendAsync(host, CreateToken(), EstimatePath(categoryId, reference, area, label));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedReads, fixture.Reads);
    }

    private static string EstimatePath(Guid categoryId, string reference = ProfileReference,
        string area = DiscoveryArea, string label = EstimateService) =>
        $"/api/nearfix/providers/{reference}/estimate?categoryId={categoryId}&serviceAreaKey={area}&serviceLabel={Uri.EscapeDataString(label)}";

    private sealed class EstimateFixture(ServiceEstimateInput input) : IServiceEstimateSource
    {
        public int Reads { get; private set; }

        public Task<ServiceEstimateInput?> FindAsync(string providerRef, Guid categoryId, ResolvedServiceArea area,
            string serviceLabel, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<ServiceEstimateInput?>(providerRef == ProfileReference ? input : null);
        }
    }
}

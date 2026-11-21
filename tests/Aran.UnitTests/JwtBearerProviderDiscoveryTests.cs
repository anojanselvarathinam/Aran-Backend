using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string DiscoveryArea = "fixture-area";

    [Theory]
    [InlineData("", "edge,far,unrated")]
    [InlineData("&mode=all", "edge,far,unrated")]
    [InlineData("&mode=within5km&distanceKm=0", "edge")]
    [InlineData("&mode=topRated", "far,edge,unrated")]
    public async Task ProviderDiscovery_FiltersAndReturnsOnlyPublicFields(string modeQuery, string expected)
    {
        var categoryId = Guid.NewGuid();
        var source = new DiscoveryFixture([
            DiscoveryCandidate("edge", categoryId, DiscoveryArea, 5, 3),
            DiscoveryCandidate("wrong-category", Guid.NewGuid(), DiscoveryArea, 1, 5),
            DiscoveryCandidate("far", categoryId, DiscoveryArea, 5.00001, 4),
            DiscoveryCandidate("wrong-area", categoryId, DiscoveryArea.ToUpperInvariant(), 1, 5),
            DiscoveryCandidate("unrated", categoryId, DiscoveryArea, null, null)
        ]);
        var booking = CreateBooking();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, discoverySource: source);
        await SeedDiscoveryCategoryAsync(host, categoryId, active: true);

        using var response = await SendAsync(host, CreateToken(), DiscoveryPath(categoryId) + modeQuery);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(expected.Split(','), items.Select(item => item.GetProperty("providerRef").GetString()));
        foreach (var item in items)
        {
            Assert.Equal(new[] { "displayName", "providerRef", "rating" },
                item.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
            var fixture = source.Candidates.Single(candidate => candidate.ProviderRef == item.GetProperty("providerRef").GetString());
            Assert.Equal(fixture.DisplayName, item.GetProperty("displayName").GetString());
            Assert.Equal(fixture.Eligibility.Rating, item.GetProperty("rating").ValueKind == JsonValueKind.Null
                ? (decimal?)null : item.GetProperty("rating").GetDecimal());
        }

        Assert.Equal(1, source.Reads);
        await AssertSummaryBookingUnchangedAsync(host, booking);
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var category = await context.ServiceCategories.AsNoTracking().SingleAsync();
        Assert.Equal((categoryId, "Fixture category", true), (category.Id, category.Name, category.IsActive));
        Assert.Equal(1, await context.Bookings.CountAsync());
    }

    [Theory]
    [InlineData("missing-token", HttpStatusCode.Unauthorized)]
    [InlineData("invalid-token", HttpStatusCode.Unauthorized)]
    [InlineData("provider", HttpStatusCode.Forbidden)]
    [InlineData("unmapped", HttpStatusCode.Forbidden)]
    public async Task ProviderDiscovery_RequiresAuthenticatedMappedCustomer(string scenario, HttpStatusCode expected)
    {
        BookingActor? actor = scenario switch
        {
            "provider" => new(Guid.NewGuid(), BookingActorRole.Provider),
            "unmapped" => null,
            _ => new(Guid.NewGuid(), BookingActorRole.Customer)
        };
        var source = new DiscoveryFixture([]);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), discoverySource: source);
        var token = scenario == "missing-token" ? null : CreateToken(scenario == "invalid-token" ? "wrong-signature" : null);

        using var response = await SendAsync(host, token, DiscoveryPath(Guid.NewGuid()));
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
        Assert.Equal(0, source.Reads);
    }

    [Theory]
    [InlineData("serviceAreaKey=fixture-area")]
    [InlineData("categoryId=invalid&serviceAreaKey=fixture-area")]
    [InlineData("categoryId=00000000-0000-0000-0000-000000000000&serviceAreaKey=fixture-area")]
    [InlineData("categoryId={category}")]
    [InlineData("categoryId={category}&serviceAreaKey=%20")]
    [InlineData("categoryId={category}&serviceAreaKey=fixture-area&mode=")]
    [InlineData("categoryId={category}&serviceAreaKey=fixture-area&mode=1")]
    [InlineData("categoryId={category}&serviceAreaKey=fixture-area&mode=all&mode=topRated")]
    public async Task ProviderDiscovery_RejectsInvalidQuery(string query)
    {
        var source = new DiscoveryFixture([]);
        await using var host = await CreateTestHostAsync(
            new RecordingLookup(new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), discoverySource: source);

        var path = "/api/nearfix/providers?" + query.Replace("{category}", Guid.NewGuid().ToString());
        using var response = await SendAsync(host, CreateToken(), path);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, source.Reads);
    }

    [Theory]
    [InlineData("unknown", 0)]
    [InlineData("inactive", 0)]
    [InlineData("uncovered", 1)]
    public async Task ProviderDiscovery_ReturnsEmptyForValidSearchWithoutEligibleProviders(string scenario, int expectedReads)
    {
        var categoryId = Guid.NewGuid();
        var source = new DiscoveryFixture([DiscoveryCandidate("uncovered", categoryId, "other-area", 1, 5)]);
        await using var host = await CreateTestHostAsync(
            new RecordingLookup(new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), discoverySource: source);
        if (scenario != "unknown")
            await SeedDiscoveryCategoryAsync(host, categoryId, active: scenario != "inactive");

        using var response = await SendAsync(host, CreateToken(), DiscoveryPath(categoryId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedReads, source.Reads);
    }

    private static string DiscoveryPath(Guid categoryId) =>
        $"/api/nearfix/providers?categoryId={categoryId}&serviceAreaKey={DiscoveryArea}";

    private static ProviderDiscoveryCandidate DiscoveryCandidate(
        string reference, Guid categoryId, string area, double? distance, decimal? rating) =>
        new(new ProviderCandidate(Guid.NewGuid(), [categoryId], [new ResolvedServiceArea(area)])
            { DistanceKm = distance, Rating = rating }, reference, $"{reference} display name");

    private static async Task SeedDiscoveryCategoryAsync(WebApplication host, Guid categoryId, bool active)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        context.ServiceCategories.Add(new ServiceCategory { Id = categoryId, Name = "Fixture category", IsActive = active });
        await context.SaveChangesAsync();
    }

    private sealed class DiscoveryFixture(IReadOnlyList<ProviderDiscoveryCandidate> candidates) : IProviderDiscoverySource
    {
        public IReadOnlyList<ProviderDiscoveryCandidate> Candidates => candidates;
        public int Reads { get; private set; }

        public Task<IReadOnlyList<ProviderDiscoveryCandidate>> FindAsync(
            Guid categoryId, ResolvedServiceArea area, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(candidates);
        }
    }
}

using System.Net;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string ProfileReference = "fixture-public-provider";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProviderProfileDetails_ReturnsOnlyPublicFieldsWithoutWriting(bool hasMetrics)
    {
        var categoryId = Guid.NewGuid();
        var booking = CreateBooking();
        var input = ProfileInput(categoryId, hasMetrics);
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            profileSource: new ProfileFixture(input));
        await SeedDiscoveryCategoryAsync(host, categoryId, active: true);

        using var response = await SendAsync(host, CreateToken(), ProfilePath(categoryId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var profile = json.RootElement;
        string[] fields = hasMetrics
            ? ["displayName", "experienceYears", "providerRef", "rating", "serviceLabels"]
            : ["displayName", "providerRef", "rating", "serviceLabels"];
        Assert.Equal(fields, profile.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal(ProfileReference, profile.GetProperty("providerRef").GetString());
        Assert.Equal(input.DisplayName, profile.GetProperty("displayName").GetString());
        Assert.Equal(input.OfferedServices, profile.GetProperty("serviceLabels").EnumerateArray().Select(label => label.GetString()));
        if (hasMetrics)
        {
            Assert.Equal(4.5m, profile.GetProperty("rating").GetDecimal());
            Assert.Equal(8, profile.GetProperty("experienceYears").GetInt32());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, profile.GetProperty("rating").ValueKind);
        }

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
    public async Task ProviderProfileDetails_RequiresAuthenticatedMappedCustomer(string scenario, HttpStatusCode expected)
    {
        var categoryId = Guid.NewGuid();
        BookingActor? actor = scenario switch
        {
            "provider" => new(Guid.NewGuid(), BookingActorRole.Provider),
            "unmapped" => null,
            _ => new(Guid.NewGuid(), BookingActorRole.Customer)
        };
        var source = new ProfileFixture(ProfileInput(categoryId));
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), profileSource: source);
        var token = scenario == "missing-token" ? null : CreateToken(scenario == "invalid-token" ? "wrong-signature" : null);

        using var response = await SendAsync(host, token, ProfilePath(categoryId));
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
        Assert.Equal(0, source.Reads);
    }

    [Theory]
    [InlineData("unknown-reference")]
    [InlineData("internal-id")]
    [InlineData("inactive-provider")]
    [InlineData("wrong-category")]
    [InlineData("wrong-area")]
    [InlineData("inactive-category")]
    [InlineData("unknown-category")]
    public async Task ProviderProfileDetails_ConcealsUnavailableProfiles(string scenario)
    {
        var categoryId = Guid.NewGuid();
        var input = ProfileInput(scenario == "wrong-category" ? Guid.NewGuid() : categoryId);
        var source = new ProfileFixture(input, active: scenario != "inactive-provider");
        await using var host = await CreateTestHostAsync(new RecordingLookup(
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), profileSource: source);
        if (scenario != "unknown-category")
            await SeedDiscoveryCategoryAsync(host, categoryId, active: scenario != "inactive-category");

        var providerRef = scenario switch
        {
            "unknown-reference" => "missing",
            "internal-id" => input.Candidate.ProviderId.ToString(),
            _ => ProfileReference
        };
        var area = scenario == "wrong-area" ? DiscoveryArea.ToUpperInvariant() : DiscoveryArea;
        using var response = await SendAsync(host, CreateToken(), ProfilePath(categoryId, providerRef, area));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("serviceAreaKey=fixture-area")]
    [InlineData("categoryId=invalid&serviceAreaKey=fixture-area")]
    [InlineData("categoryId={category}")]
    [InlineData("categoryId={category}&serviceAreaKey=%20")]
    [InlineData("categoryId={category}&serviceAreaKey=fixture-area&serviceAreaKey=other")]
    public async Task ProviderProfileDetails_RejectsInvalidSearchContext(string query)
    {
        var categoryId = Guid.NewGuid();
        var source = new ProfileFixture(ProfileInput(categoryId));
        await using var host = await CreateTestHostAsync(new RecordingLookup(
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)), profileSource: source);

        using var response = await SendAsync(host, CreateToken(),
            $"/api/nearfix/providers/{ProfileReference}?" + query.Replace("{category}", categoryId.ToString()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, source.Reads);
    }

    private static string ProfilePath(Guid categoryId, string providerRef = ProfileReference, string area = DiscoveryArea) =>
        $"/api/nearfix/providers/{providerRef}?categoryId={categoryId}&serviceAreaKey={area}";

    private static ProviderProfileInput ProfileInput(Guid categoryId, bool hasMetrics = true) =>
        new(new ProviderCandidate(Guid.NewGuid(), [categoryId], [new ResolvedServiceArea(DiscoveryArea)])
            { Rating = hasMetrics ? 4.5m : null, DistanceKm = 2.25 },
            "Fixture provider", ["Leak repair", "Drain cleaning"], hasMetrics ? 8 : null);

    private sealed class ProfileFixture(ProviderProfileInput profile, bool active = true) : IProviderProfileDetailsSource
    {
        public int Reads { get; private set; }

        public Task<ProviderProfileInput?> FindActiveAsync(string providerRef, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<ProviderProfileInput?>(active && providerRef == ProfileReference ? profile : null);
        }
    }
}

using System.Net;
using System.Net.Http.Json;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Aran.UnitTests;

public sealed class ServiceDiscoveryTests : IDisposable
{
    private const string Route = "/api/service-discovery";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly SyntheticProviderJobState _jobs = new();

    public ServiceDiscoveryTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
        }

        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection).AddInterceptors(SqliteTestCompatibility.SchemaCommands));
                services.AddProviderServices();
                services.AddSingleton<Aran.Api.Services.IEmailSender, SyntheticEmailSender>();
                services.AddSingleton<IProviderJobState>(_jobs);
                services.AddServiceDiscoveryServices();
                services.AddControllers().AddApplicationPart(typeof(ServiceDiscoveryController).Assembly);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
        _client = _host.GetTestClient();
    }

    [Fact]
    public async Task SearchReturnsEmptyResultsWhenNoProvidersMatch()
    {
        var results = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>($"{Route}/search");
        Assert.Empty(results!);
    }

    [Fact]
    public async Task KeywordSearchMatchesProviderNameOrCategoryAndExcludesIneligibleProviders()
    {
        var plumbing = await SeedCategory("Plumbing");
        var publicProvider = await SeedProvider("Ava", ProviderVerificationStatus.Verified, true, true, [plumbing]);
        await SeedProvider("Plumbing Pending", ProviderVerificationStatus.Pending, true, true, [plumbing]);
        await SeedProvider("Inactive Plumber", ProviderVerificationStatus.Verified, false, true, [plumbing]);

        var byCategory = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?keyword=PLUMB");
        var byName = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?keyword=ava");

        Assert.Equal(publicProvider.ProviderId, Assert.Single(byCategory!).ProviderId);
        Assert.Equal(publicProvider.ProviderId, Assert.Single(byName!).ProviderId);
    }

    [Fact]
    public async Task CategoryAndAvailabilityFiltersCanBeCombined()
    {
        var plumbing = await SeedCategory("Plumbing");
        var electrical = await SeedCategory("Electrical");
        var available = await SeedProvider("Available", ProviderVerificationStatus.Verified, true, true, [plumbing]);
        await SeedProvider("Unavailable", ProviderVerificationStatus.Verified, true, false, [plumbing]);
        await SeedProvider("Other category", ProviderVerificationStatus.Verified, true, true, [electrical]);

        var results = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?categoryId={plumbing.CategoryId}&isAvailable=true");

        Assert.Equal(available.ProviderId, Assert.Single(results!).ProviderId);
    }

    [Theory]
    [InlineData("latitude=1")]
    [InlineData("longitude=1")]
    [InlineData("radiusMeters=1000")]
    [InlineData("latitude=91&longitude=0")]
    [InlineData("latitude=0&longitude=0&radiusMeters=0")]
    [InlineData("latitude=0&longitude=0&radiusMeters=100001")]
    public async Task SearchRejectsInvalidLocationAndRadius(string query)
    {
        var response = await _client.GetAsync($"{Route}/search?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LocationSearchFiltersByRadiusAndSortsByApproximateDistance()
    {
        var category = await SeedCategory("General");
        var farther = await SeedProvider("Farther", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 0, longitude: 0.02);
        var closer = await SeedProvider("Closer", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 0, longitude: 0.01);
        await SeedProvider("Outside", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 0, longitude: 1);

        var results = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?latitude=0&longitude=0&radiusMeters=5000");

        var actual = results!;
        Assert.Equal(new[] { closer.ProviderId, farther.ProviderId }, actual.Select(provider => provider.ProviderId));
        Assert.True(actual[0].ApproximateDistanceMeters < actual[1].ApproximateDistanceMeters);
    }

    [Fact]
    public async Task SearchPaginationUsesDeterministicOrdering()
    {
        var category = await SeedCategory("General");
        var first = await SeedProvider("Alpha", ProviderVerificationStatus.Verified, true, true, [category]);
        var second = await SeedProvider("Beta", ProviderVerificationStatus.Verified, true, true, [category]);
        await SeedProvider("Gamma", ProviderVerificationStatus.Verified, true, true, [category]);

        var pageOne = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?page=1&pageSize=1");
        var pageTwo = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(
            $"{Route}/search?page=2&pageSize=1");

        Assert.Equal(first.ProviderId, Assert.Single(pageOne!).ProviderId);
        Assert.Equal(second.ProviderId, Assert.Single(pageTwo!).ProviderId);
    }

    [Fact]
    public async Task PublicSearchDoesNotExposeUserIdOrExactCoordinates()
    {
        var category = await SeedCategory("General");
        var provider = await SeedProvider("Public", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 6.9, longitude: 79.8);

        var response = await _client.GetAsync($"{Route}/search?latitude=6.9&longitude=79.8");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Contains(provider.ProviderId.ToString(), json);
        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CategoryDiscoveryCountsOnlyEligibleProvidersAndOmitsInactiveCategories()
    {
        var active = await SeedCategory("Plumbing");
        await SeedCategory("Inactive category", isActive: false);
        await SeedProvider("Visible", ProviderVerificationStatus.Verified, true, true, [active]);
        await SeedProvider("Pending", ProviderVerificationStatus.Pending, true, true, [active]);
        await SeedProvider("Inactive provider", ProviderVerificationStatus.Verified, false, true, [active]);

        var results = await _client.GetFromJsonAsync<List<ServiceDiscoveryCategoryResponse>>($"{Route}/categories");

        var result = Assert.Single(results!);
        Assert.Equal(active.CategoryId, result.CategoryId);
        Assert.Equal(1, result.EligibleProviderCount);
    }

    [Theory]
    [InlineData("/api/service-discovery/search")]
    [InlineData("/api/providers/nearby")]
    public async Task CoverageUsesUnroundedDistanceAndFiltersBeforePagination(string endpoint)
    {
        var category = await SeedCategory("Coverage");
        var boundaryLongitude = 1000d / 6_371_000 * 180 / Math.PI;
        await SeedProvider("Unconfigured", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0, serviceRadiusKm: null);
        await SeedProvider("Missing coordinates", ProviderVerificationStatus.Verified, true, true,
            [category], serviceRadiusKm: 1);
        var inside = await SeedProvider("Inside", ProviderVerificationStatus.Verified, true, true,
            [category], 0, boundaryLongitude / 2, 1);
        var boundary = await SeedProvider("Boundary", ProviderVerificationStatus.Verified, true, true,
            [category], 0, boundaryLongitude, 1);
        await SeedProvider("Outside by one millimetre", ProviderVerificationStatus.Verified, true, true,
            [category], 0, boundaryLongitude * 1.000001, 1);
        await SeedProvider("Unverified", ProviderVerificationStatus.Pending, true, true,
            [category], 0, 0, 1);
        await SeedProvider("Inactive", ProviderVerificationStatus.Verified, false, true,
            [category], 0, 0, 1);
        var inactiveCategory = await SeedCategory("Hidden", false);
        await SeedProvider("Wrong category", ProviderVerificationStatus.Verified, true, true,
            [inactiveCategory], 0, 0, 1);
        Assert.InRange(Math.Abs(ProviderService.HaversineDistanceMeters(0, 0, 0, boundaryLongitude) - 1000), 0, 1e-10);
        var query = $"?latitude=0&longitude=0&radiusMeters=5000&categoryId={category.CategoryId}";
        using var all = System.Text.Json.JsonDocument.Parse(await _client.GetStringAsync(endpoint + query));
        Assert.Equal(new[] { inside.ProviderId, boundary.ProviderId }, all.RootElement.EnumerateArray()
            .Select(x => x.GetProperty("providerId").GetGuid()));
        using var page = System.Text.Json.JsonDocument.Parse(await _client.GetStringAsync(endpoint + query + "&page=2&pageSize=1"));
        Assert.Equal(boundary.ProviderId, Assert.Single(page.RootElement.EnumerateArray()).GetProperty("providerId").GetGuid());
        using var last = System.Text.Json.JsonDocument.Parse(await _client.GetStringAsync(endpoint + query + "&page=3&pageSize=1"));
        Assert.Empty(last.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task CategoryCountsIncludeKnownBusyButExcludeOfflineAndUnknown()
    {
        var category = await SeedCategory("Availability");
        await SeedProvider("Available", ProviderVerificationStatus.Verified, true, true, [category]);
        var busy = await SeedProvider("Busy", ProviderVerificationStatus.Verified, true, false, [category]);
        await SeedProvider("Offline", ProviderVerificationStatus.Verified, true, false, [category]);
        var unknown = await SeedProvider("Unknown", ProviderVerificationStatus.Verified, true, true, [category]);
        _jobs.Set(busy.ProviderId, new ProviderJobState(true, Guid.NewGuid()));
        _jobs.Set(unknown.ProviderId, ProviderJobState.Unavailable);
        var result = Assert.Single((await _client.GetFromJsonAsync<List<ServiceDiscoveryCategoryResponse>>(
            $"{Route}/categories"))!);
        Assert.Equal(2, result.EligibleProviderCount);
    }

    [Fact]
    public async Task LocationWithoutSearchRadiusStillEnforcesProviderCoverageButBrowsingDoesNot()
    {
        var category = await SeedCategory("Coverage");
        var configured = await SeedProvider("Configured", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0, 1);
        await SeedProvider("Unconfigured", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0, null);
        await SeedProvider("Outside", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 1, 1);
        var located = await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>($"{Route}/search?latitude=0&longitude=0");
        Assert.Equal(configured.ProviderId, Assert.Single(located!).ProviderId);
        Assert.Equal(3, (await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>($"{Route}/search"))!.Count);
    }

    [Fact]
    public async Task AvailablePrecedesBusyThenOfflineAndUnknownIsExcludedBeforePaging()
    {
        var category = await SeedCategory("Availability");
        var busyNear = await SeedProvider("Busy near", ProviderVerificationStatus.Verified, true, false,
            [category], 0, 0.001, 100);
        var availableNear = await SeedProvider("Available near", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0.01, 100);
        var availableFar = await SeedProvider("Available far", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0.02, 100);
        var offline = await SeedProvider("Offline", ProviderVerificationStatus.Verified, true, false,
            [category], 0, 0, 100);
        var unknown = await SeedProvider("Unknown", ProviderVerificationStatus.Verified, true, true,
            [category], 0, 0, 100);
        _jobs.Set(busyNear.ProviderId, new ProviderJobState(true, Guid.NewGuid()));
        _jobs.Set(unknown.ProviderId, ProviderJobState.Unavailable);
        var query = $"{Route}/search?latitude=0&longitude=0&radiusMeters=5000&categoryId={category.CategoryId}";
        var results = (await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(query))!;
        Assert.Equal(new[] { availableNear.ProviderId, availableFar.ProviderId, busyNear.ProviderId, offline.ProviderId },
            results.Select(x => x.ProviderId));
        Assert.Equal(new[] { "Available", "Available", "Busy", "Offline" }, results.Select(x => x.Availability));
        var page = (await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(query + "&page=3&pageSize=1"))!;
        Assert.Equal(busyNear.ProviderId, Assert.Single(page).ProviderId);
        var last = (await _client.GetFromJsonAsync<List<ServiceDiscoveryProviderResponse>>(query + "&page=4&pageSize=1"))!;
        Assert.False(Assert.Single(last).IsAvailable);
        var nearby = (await _client.GetFromJsonAsync<List<NearbyProviderResponse>>(
            $"/api/providers/nearby?latitude=0&longitude=0&radiusMeters=5000&categoryId={category.CategoryId}"))!;
        Assert.Equal(new[] { availableNear.ProviderId, availableFar.ProviderId, busyNear.ProviderId, offline.ProviderId }, nearby.Select(x => x.ProviderId));
    }

    private async Task<ServiceCategory> SeedCategory(string name, bool isActive = true)
    {
        using var db = new AranDbContext(_options);
        var category = new ServiceCategory
        {
            CategoryId = Guid.NewGuid(),
            Name = name,
            IsActive = isActive
        };
        db.ServiceCategories.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    private async Task<Provider> SeedProvider(
        string displayName,
        ProviderVerificationStatus verificationStatus,
        bool isActive,
        bool isAvailable,
        IReadOnlyCollection<ServiceCategory> categories,
        double? latitude = null,
        double? longitude = null,
        int? serviceRadiusKm = 100)
    {
        using var db = new AranDbContext(_options);
        var provider = new Provider
        {
            ProviderId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            DisplayName = displayName,
            ExperienceYears = 2,
            VerificationStatus = verificationStatus,
            IsActive = isActive,
            IsAvailable = isAvailable,
            Latitude = latitude,
            Longitude = longitude,
            ServiceRadiusKm = serviceRadiusKm,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Providers.Add(provider);
        foreach (var category in categories)
        {
            db.ProviderCategories.Add(new ProviderCategory
            {
                ProviderId = provider.ProviderId,
                CategoryId = category.CategoryId
            });
        }

        await db.SaveChangesAsync();
        return provider;
    }

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _connection.Dispose();
    }
}

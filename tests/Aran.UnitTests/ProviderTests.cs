using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Aran.UnitTests;

public sealed class ProviderTests : IDisposable
{
    private const string Route = "/api/providers";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public ProviderTests()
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
                services.AddScoped<IProviderService, ProviderService>();
                services.AddSingleton<IProviderJobState, SyntheticProviderJobState>();
                services.AddAuthentication("Bearer").AddJwtBearer("Bearer", _ => { });
                services.AddAuthorization();
                services.AddControllers().AddApplicationPart(typeof(ProvidersController).Assembly);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
        _client = _host.GetTestClient();
    }

    [Fact]
    public async Task EmptyProviderListReturnsEmptyArray()
    {
        var response = await _client.GetFromJsonAsync<List<ProviderResponse>>(Route);
        Assert.Empty(response!);
    }

    [Fact]
    public async Task ListIncludesOnlyActiveVerifiedProviders()
    {
        var category = await SeedCategory("Plumbing");
        var visible = await SeedProvider("Visible", ProviderVerificationStatus.Verified, true, true, [category]);
        await SeedProvider("Pending", ProviderVerificationStatus.Pending, true, true, [category]);
        await SeedProvider("Rejected", ProviderVerificationStatus.Rejected, true, true, [category]);
        await SeedProvider("Inactive", ProviderVerificationStatus.Verified, false, true, [category]);

        var response = await _client.GetFromJsonAsync<List<ProviderResponse>>(Route);

        Assert.Equal(visible.ProviderId, Assert.Single(response!).ProviderId);
    }

    [Fact]
    public async Task UnknownProviderReturns404()
    {
        var response = await _client.GetAsync($"{Route}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ProviderDetailsHideUserIdAndExactCoordinates()
    {
        var category = await SeedCategory("Plumbing");
        var provider = await SeedProvider("Public profile", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 6.9, longitude: 79.8);

        var response = await _client.GetAsync($"{Route}/{provider.ProviderId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CategoryFilterOnlyReturnsProvidersAssignedToActiveCategory()
    {
        var plumbing = await SeedCategory("Plumbing");
        var electrical = await SeedCategory("Electrical");
        var inactiveCategory = await SeedCategory("Inactive", isActive: false);
        var expected = await SeedProvider("Plumber", ProviderVerificationStatus.Verified, true, true, [plumbing]);
        await SeedProvider("Electrician", ProviderVerificationStatus.Verified, true, true, [electrical]);
        await SeedProvider("Inactive category", ProviderVerificationStatus.Verified, true, true, [inactiveCategory]);

        var response = await _client.GetFromJsonAsync<List<ProviderResponse>>($"{Route}?categoryId={plumbing.CategoryId}");

        var provider = Assert.Single(response!);
        Assert.Equal(expected.ProviderId, provider.ProviderId);
        Assert.Equal("Plumbing", Assert.Single(provider.Categories).Name);
    }

    [Fact]
    public async Task NearbySearchReturnsApproximateDistanceWithoutCoordinatesOrUserId()
    {
        var category = await SeedCategory("Plumbing");
        var nearby = await SeedProvider("Nearby", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 0, longitude: 0.01);
        var offline = await SeedProvider("Unavailable", ProviderVerificationStatus.Verified, true, false,
            [category], latitude: 0, longitude: 0.001);
        await SeedProvider("Far", ProviderVerificationStatus.Verified, true, true,
            [category], latitude: 0, longitude: 1);

        var response = await _client.GetAsync($"{Route}/nearby?latitude=0&longitude=0&radiusMeters=2000");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await response.Content.ReadFromJsonAsync<List<NearbyProviderResponse>>();
        // Available first; an Offline provider in range is listed after them, marked unavailable.
        Assert.Equal(new[] { nearby.ProviderId, offline.ProviderId }, results!.Select(x => x.ProviderId));
        var result = results[0];
        Assert.InRange(result.ApproximateDistanceMeters, 1_100, 1_120);
        Assert.False(results[1].IsAvailable);

        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("latitude=91&longitude=0&radiusMeters=1000")]
    [InlineData("latitude=0&longitude=181&radiusMeters=1000")]
    [InlineData("latitude=0&longitude=0&radiusMeters=0")]
    [InlineData("latitude=0&longitude=0&radiusMeters=100001")]
    public async Task NearbySearchRejectsInvalidCoordinatesAndRadius(string query)
    {
        var response = await _client.GetAsync($"{Route}/nearby?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ListPaginationHasStableOrdering()
    {
        var category = await SeedCategory("General");
        var first = await SeedProvider("Alpha", ProviderVerificationStatus.Verified, true, true, [category]);
        var second = await SeedProvider("Beta", ProviderVerificationStatus.Verified, true, true, [category]);
        await SeedProvider("Gamma", ProviderVerificationStatus.Verified, true, true, [category]);

        var pageOne = await _client.GetFromJsonAsync<List<ProviderResponse>>($"{Route}?page=1&pageSize=1");
        var pageTwo = await _client.GetFromJsonAsync<List<ProviderResponse>>($"{Route}?page=2&pageSize=1");

        Assert.Equal(first.ProviderId, Assert.Single(pageOne!).ProviderId);
        Assert.Equal(second.ProviderId, Assert.Single(pageTwo!).ProviderId);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=2147483647")]
    [InlineData("pageSize=101")]
    public async Task ListRejectsInvalidPagination(string query)
    {
        var response = await _client.GetAsync($"{Route}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void ProviderRequestsValidateNamesExperienceCoordinatesAndCategories()
    {
        var valid = ValidCreateRequest();
        Assert.True(Validator.TryValidateObject(valid, new ValidationContext(valid), [], true));

        Assert.False(Validate(new ProviderCreateRequest
        {
            DisplayName = new string('x', 151), ExperienceYears = -1,
            Latitude = 91, Longitude = 181, CategoryIds = [Guid.Empty, Guid.Empty]
        }));
        Assert.False(Validate(new ProviderUpdateRequest
        {
            DisplayName = "Provider", ExperienceYears = 0, Latitude = 1,
            CategoryIds = [Guid.NewGuid()]
        }));
        Assert.False(Validate(new ProviderCreateRequest
        {
            DisplayName = "Provider", ExperienceYears = 0,
            CategoryIds = [Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")]
        }));

        static bool Validate(object request) =>
            Validator.TryValidateObject(request, new ValidationContext(request), [], true);
    }

    [Theory]
    [InlineData("POST", "", "{\"displayName\":\"A\",\"experienceYears\":0,\"categoryIds\":[]}")]
    [InlineData("PUT", "/00000000-0000-0000-0000-000000000001", "{\"displayName\":\"A\",\"experienceYears\":0,\"categoryIds\":[]}")]
    [InlineData("PATCH", "/00000000-0000-0000-0000-000000000001/status", "{\"isAvailable\":true}")]
    public async Task ProviderWritesRejectFakeRoleHeaders(string method, string suffix, string body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Route + suffix)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Role", "Admin");
        request.Headers.Add("X-UserId", Guid.NewGuid().ToString());

        var response = await _client.SendAsync(request);

        Assert.Equal(method == "POST" ? HttpStatusCode.Unauthorized : HttpStatusCode.ServiceUnavailable, response.StatusCode);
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
        double? longitude = null)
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
            ServiceRadiusKm = 100, // Explicitly configured synthetic discovery fixtures.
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

    private static ProviderCreateRequest ValidCreateRequest() => new()
    {
        DisplayName = "Provider",
        ExperienceYears = 3,
        CategoryIds = [Guid.NewGuid()]
    };

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _connection.Dispose();
    }
}

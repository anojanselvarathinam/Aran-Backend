using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string BookingCreationPath = "/api/nearfix/bookings";
    private const string BookingServiceName = "Leak repair";
    private const string BookingArea = "test-area";
    private readonly Guid _createProviderId = Guid.NewGuid();
    private readonly Guid _createCategoryId = Guid.NewGuid();

    [Fact]
    public async Task BookingCreation_UsesMappedCustomerAndReturnsOnlySavedIdAndStatus()
    {
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var bodyCustomerId = Guid.NewGuid();
        var profileLookup = CreateProfileLookup();
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), providerLookup: profileLookup);

        using var response = await PostBookingAsync(host, CreateToken(), CreateBookingBody(bodyCustomerId));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = json.RootElement;
        Assert.Equal(new[] { "bookingId", "status" }, result.EnumerateObject().Select(property => property.Name).Order());
        var id = result.GetProperty("bookingId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("pending", result.GetProperty("status").GetString());

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await context.Bookings.AsNoTracking().SingleAsync();
        Assert.Equal(id, saved.Id);
        Assert.Equal(actor.Id, saved.CustomerId);
        Assert.NotEqual(bodyCustomerId, saved.CustomerId);
        Assert.Equal(_createProviderId, saved.ProviderId);
        Assert.Equal(_createCategoryId, saved.CategoryId);
        Assert.Equal(BookingServiceName, saved.ServiceName);
        Assert.Equal(BookingArea, saved.ServiceAreaKey);
        Assert.Equal("pending", saved.Status);
        Assert.Equal(_createProviderId, Assert.Single(profileLookup.RequestedProviderIds));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task BookingCreation_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var lookup = new RecordingLookup(new BookingActor(Guid.NewGuid(), BookingActorRole.Customer));
        var profileLookup = CreateProfileLookup();
        await using var host = await CreateTestHostAsync(lookup, providerLookup: profileLookup);
        var token = invalidCase is null ? null : CreateToken(invalidCase);

        using var response = await PostBookingAsync(host, token, CreateBookingBody());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
        Assert.Empty(profileLookup.RequestedProviderIds);
        await AssertNoBookingsAsync(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingCreation_DeniesUnmappedAndProviderIdentities(bool mappedProvider)
    {
        BookingActor? actor = mappedProvider ? new BookingActor(Guid.NewGuid(), BookingActorRole.Provider) : null;
        var profileLookup = CreateProfileLookup();
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), providerLookup: profileLookup);

        using var response = await PostBookingAsync(host, CreateToken(role: "Customer"), CreateBookingBody());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(profileLookup.RequestedProviderIds);
        await AssertNoBookingsAsync(host);
    }

    [Theory]
    [InlineData("missing-service")]
    [InlineData("ineligible-service")]
    [InlineData("uncovered-area")]
    [InlineData("wrong-category")]
    [InlineData("past-time")]
    public async Task BookingCreation_RejectsInvalidOrIneligibleRequestsWithoutSaving(string invalidCase)
    {
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), providerLookup: CreateProfileLookup());

        using var response = await PostBookingAsync(host, CreateToken(), CreateBookingBody(invalidCase: invalidCase));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoBookingsAsync(host);
    }

    private object CreateBookingBody(Guid? customerId = null, string? invalidCase = null) => new
    {
        customerId,
        providerId = _createProviderId,
        categoryId = invalidCase == "wrong-category" ? Guid.NewGuid() : _createCategoryId,
        serviceName = invalidCase switch
        {
            "missing-service" => null,
            "ineligible-service" => "Unoffered service",
            _ => BookingServiceName
        },
        serviceAreaKey = invalidCase == "uncovered-area" ? "uncovered-area" : BookingArea,
        requestedAt = DateTimeOffset.UtcNow.AddDays(invalidCase == "past-time" ? -1 : 1)
    };

    private RecordingProviderLookup CreateProfileLookup() =>
        new(new ProviderProfileInput(
            new ProviderCandidate(_createProviderId, [_createCategoryId], [new ResolvedServiceArea(BookingArea)]),
            "Synthetic provider", [BookingServiceName]));

    private static async Task<HttpResponseMessage> PostBookingAsync(WebApplication host, string? token, object body)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, BookingCreationPath) { Content = JsonContent.Create(body) };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task AssertNoBookingsAsync(WebApplication host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        Assert.False(await context.Bookings.AnyAsync());
    }

    private sealed class RecordingProviderLookup(ProviderProfileInput profile) : IBookingProviderProfileLookup
    {
        public List<Guid> RequestedProviderIds { get; } = [];

        public Task<ProviderProfileInput?> FindAsync(Guid providerId, CancellationToken cancellationToken)
        {
            RequestedProviderIds.Add(providerId);
            return Task.FromResult<ProviderProfileInput?>(providerId == profile.Candidate.ProviderId ? profile : null);
        }
    }
}

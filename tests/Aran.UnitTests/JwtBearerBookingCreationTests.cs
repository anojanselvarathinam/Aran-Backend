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

    [Theory]
    [InlineData("2099-01-01T10:00:00Z", 0)]
    [InlineData("2099-01-01T15:30:00+05:30", 330)]
    public async Task BookingCreation_UsesMappedCustomerAndReturnsOnlySavedIdAndStatus(string requestedAt, int offsetMinutes)
    {
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var bodyCustomerId = Guid.NewGuid();
        var profileLookup = CreateProfileLookup();
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), providerLookup: profileLookup);

        using var response = await PostBookingAsync(host, CreateToken(), CreateBookingBody(bodyCustomerId, requestedAt: requestedAt));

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
        var expectedUtc = new DateTimeOffset(2099, 1, 1, 10, 0, 0, TimeSpan.Zero);
        Assert.True(expectedUtc.ToOffset(TimeSpan.FromMinutes(offsetMinutes))
            .EqualsExact(saved.RequestedAt));
        Assert.Equal("pending", saved.Status);
        Assert.Null(saved.SelectedPaymentMethod);
        Assert.Null(saved.CashAcknowledgedAtUtc);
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
    [InlineData("missing-provider")]
    [InlineData("unknown-provider")]
    [InlineData("missing-category")]
    [InlineData("missing-service")]
    [InlineData("missing-area")]
    [InlineData("missing-time")]
    [InlineData("ineligible-service")]
    [InlineData("uncovered-area")]
    [InlineData("wrong-category")]
    [InlineData("past-time")]
    [InlineData("offset-free-time")]
    [InlineData("out-of-range-offset")]
    public async Task BookingCreation_RejectsInvalidOrIneligibleRequestsWithoutSaving(string invalidCase)
    {
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), providerLookup: CreateProfileLookup());

        using var response = await PostBookingAsync(host, CreateToken(), CreateBookingBody(invalidCase: invalidCase));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoBookingsAsync(host);
    }

    [Theory]
    [InlineData("2030-01-01T15:29:00+05:30", HttpStatusCode.BadRequest)]
    [InlineData("2030-01-01T15:31:00+05:30", HttpStatusCode.Created)]
    public async Task BookingCreation_ComparesRequestedTimeAndCurrentTimeAsInstants(
        string requestedAt, HttpStatusCode expectedStatus)
    {
        var now = new DateTimeOffset(2030, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor),
            providerLookup: CreateProfileLookup(), bookingClock: new FixedBookingClock(now));

        using var response = await PostBookingAsync(host, CreateToken(), CreateBookingBody(requestedAt: requestedAt));

        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedStatus == HttpStatusCode.BadRequest)
        {
            await AssertNoBookingsAsync(host);
            return;
        }

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await context.Bookings.AsNoTracking().SingleAsync();
        Assert.Equal(now.AddMinutes(1), saved.RequestedAt.ToUniversalTime());
    }

    private sealed class FixedBookingClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private object CreateBookingBody(Guid? customerId = null, string? invalidCase = null, string? requestedAt = null) => new
    {
        customerId,
        role = "Customer",
        providerId = invalidCase switch
        {
            "missing-provider" => (Guid?)null,
            "unknown-provider" => Guid.NewGuid(),
            _ => _createProviderId
        },
        categoryId = invalidCase switch
        {
            "missing-category" => (Guid?)null,
            "wrong-category" => Guid.NewGuid(),
            _ => _createCategoryId
        },
        serviceName = invalidCase switch
        {
            "missing-service" => null,
            "ineligible-service" => "Unoffered service",
            _ => BookingServiceName
        },
        serviceAreaKey = invalidCase switch
        {
            "missing-area" => null,
            "uncovered-area" => "uncovered-area",
            _ => BookingArea
        },
        requestedAt = invalidCase switch
        {
            "missing-time" => null,
            "offset-free-time" => "2099-01-01T10:00:00",
            "out-of-range-offset" => "2099-01-01T10:00:00+14:01",
            _ => (object?)requestedAt ?? DateTimeOffset.UtcNow.AddDays(invalidCase == "past-time" ? -1 : 1)
        }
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

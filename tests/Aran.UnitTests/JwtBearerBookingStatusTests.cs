using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Fact]
    public async Task BookingStatus_PersistsOnlyPermittedStepsForTheAssignedProvider()
    {
        var booking = CreateBooking();
        var provider = new BookingActor(booking.ProviderId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(provider), booking, mapBookingStatus: true);
        var token = CreateToken();

        foreach (var nextStatus in new[] { BookingStatus.ProviderConfirmed, BookingStatus.OnTheWay, BookingStatus.WorkFinished })
        {
            using var response = await PatchStatusAsync(host, booking.Id, nextStatus, token);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var saved = await ReadBookingAsync(host, booking.Id);
            Assert.Equal(nextStatus, saved.Status);
            AssertPaymentAndMilestonesUnchanged(booking, saved);

            using var repeated = await PatchStatusAsync(host, booking.Id, nextStatus, token);
            Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
            Assert.True(repeated.Headers.CacheControl?.NoStore);
            await AssertStatusAndTimestampsUnchangedAsync(host, saved);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task BookingStatus_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreateBooking();
        var lookup = new RecordingLookup(new BookingActor(booking.ProviderId, BookingActorRole.Provider));
        await using var host = await CreateTestHostAsync(lookup, booking, mapBookingStatus: true);
        var token = invalidCase is null ? null : CreateToken(invalidCase);

        using var response = await PatchStatusAsync(host, booking.Id, BookingStatus.ProviderConfirmed, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(lookup.Calls);
        await AssertStatusAndTimestampsUnchangedAsync(host, booking);
    }

    [Fact]
    public async Task BookingStatus_ConcealsMissingBookingsAndDeniesNonparticipantsOrWrongRoles()
    {
        var booking = CreateBooking();
        var provider = new BookingActor(booking.ProviderId, BookingActorRole.Provider);
        var token = CreateToken(role: "Provider");
        await using var providerHost = await CreateTestHostAsync(new RecordingLookup(provider), booking, mapBookingStatus: true);

        using var missing = await PatchStatusAsync(providerHost, Guid.NewGuid(), BookingStatus.ProviderConfirmed, token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl?.NoStore);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Empty(missingBody);
        await AssertStatusAndTimestampsUnchangedAsync(providerHost, booking);

        BookingActor?[] denied =
        [
            null,
            new(booking.CustomerId, BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.ProviderId, BookingActorRole.Customer)
        ];

        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapBookingStatus: true);
            using var response = await PatchStatusAsync(host, booking.Id, BookingStatus.ProviderConfirmed, token);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
            await AssertStatusAndTimestampsUnchangedAsync(host, booking);
        }
    }

    [Theory]
    [InlineData(BookingStatus.Pending, null)]
    [InlineData(BookingStatus.Pending, "invalid")]
    [InlineData(BookingStatus.Pending, BookingStatus.OnTheWay)]
    [InlineData(BookingStatus.OnTheWay, BookingStatus.ProviderConfirmed)]
    [InlineData(BookingStatus.WorkFinished, BookingStatus.Completed)]
    public async Task BookingStatus_RejectsInvalidTransitionsWithoutSaving(string current, string? next)
    {
        var booking = CreateBooking();
        booking.Status = current;
        var provider = new BookingActor(booking.ProviderId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(provider), booking, mapBookingStatus: true);

        using var response = await PatchStatusAsync(host, booking.Id, next, CreateToken());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        await AssertStatusAndTimestampsUnchangedAsync(host, booking);
    }

    [Fact]
    public async Task BookingStatus_StaleEfUpdateCannotOverwriteLaterProgress()
    {
        var booking = CreateBooking();
        var provider = new BookingActor(booking.ProviderId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(provider), booking, mapBookingStatus: true);
        await using var staleScope = host.Services.CreateAsyncScope();
        var staleContext = staleScope.ServiceProvider.GetRequiredService<AranDbContext>();
        var staleBooking = await staleContext.Bookings.SingleAsync(row => row.Id == booking.Id);

        var token = CreateToken();
        using var confirmed = await PatchStatusAsync(host, booking.Id, BookingStatus.ProviderConfirmed, token);
        using var onTheWay = await PatchStatusAsync(host, booking.Id, BookingStatus.OnTheWay, token);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, onTheWay.StatusCode);

        BookingProgressService.Advance(staleBooking, provider, BookingStatus.ProviderConfirmed);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => staleContext.SaveChangesAsync());

        Assert.Equal(BookingStatus.OnTheWay, (await ReadBookingAsync(host, booking.Id)).Status);
    }

    private static async Task AssertStatusAndTimestampsUnchangedAsync(WebApplication host, Booking expected)
    {
        var saved = await ReadBookingAsync(host, expected.Id);
        Assert.Equal(expected.Status, saved.Status);
        Assert.True(expected.RequestedAt.EqualsExact(saved.RequestedAt));
        Assert.True(expected.CreatedAtUtc.EqualsExact(saved.CreatedAtUtc));
        AssertPaymentAndMilestonesUnchanged(expected, saved);
    }

    private static void AssertPaymentAndMilestonesUnchanged(Booking expected, Booking saved)
    {
        Assert.Equal(expected.SelectedPaymentMethod, saved.SelectedPaymentMethod);
        Assert.Equal(expected.WorkConfirmedAtUtc, saved.WorkConfirmedAtUtc);
        Assert.Equal(expected.CashAcknowledgedAtUtc, saved.CashAcknowledgedAtUtc);
        Assert.Equal(expected.CompletedAtUtc, saved.CompletedAtUtc);
    }

    private static async Task<HttpResponseMessage> PatchStatusAsync(
        WebApplication host, Guid bookingId, string? status, string? token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/nearfix/bookings/{bookingId}/status")
        {
            Content = JsonContent.Create(new { status, role = "Provider", providerId = Guid.NewGuid() })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<Booking> ReadBookingAsync(WebApplication host, Guid bookingId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        return await context.Bookings.AsNoTracking().SingleAsync(row => row.Id == bookingId);
    }
}

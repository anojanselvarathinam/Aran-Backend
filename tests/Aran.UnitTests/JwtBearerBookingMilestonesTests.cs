using System.Net;
using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingMilestones_ReturnsOnlyStoredWorkTimestampsForEitherParticipant(bool forProvider)
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.Completed;
        var confirmedAt = DateTimeOffset.UnixEpoch.AddHours(1).ToOffset(TimeSpan.FromHours(5.5));
        booking.WorkConfirmedAtUtc = confirmedAt;
        booking.CompletedAtUtc = confirmedAt.AddMinutes(5);
        booking.CashAcknowledgedAtUtc = confirmedAt.AddMinutes(1);
        var lookup = new HistoryParticipantLookup(HistoryActor(booking, forProvider));
        await using var host = await CreateTestHostAsync(lookup, booking);
        var token = CreateToken();
        var path = MilestonesPath(booking.Id);

        using var response = await SendAsync(host, token, path);
        var json = await ReadMilestonesAsync(response, booking.Id);
        Assert.True(confirmedAt.ToUniversalTime().EqualsExact(json.GetProperty("workConfirmedAtUtc").GetDateTimeOffset()));
        Assert.True(confirmedAt.AddMinutes(5).ToUniversalTime().EqualsExact(json.GetProperty("completedAtUtc").GetDateTimeOffset()));

        using var missing = await SendAsync(host, token, MilestonesPath(Guid.NewGuid()));
        await AssertMilestonesHiddenAsync(missing);

        lookup.Actor = new BookingActor(Guid.NewGuid(), lookup.Actor.Role);
        using var unrelated = await SendAsync(host, token, path);
        await AssertMilestonesHiddenAsync(unrelated);

        var participant = HistoryActor(booking, forProvider);
        lookup.Actor = new BookingActor(participant.Id,
            forProvider ? BookingActorRole.Customer : BookingActorRole.Provider);
        using var wrongRole = await SendAsync(host, token, path);
        await AssertMilestonesHiddenAsync(wrongRole);

        using var anonymous = await SendAsync(host, null, path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Bearer", Assert.Single(anonymous.Headers.WwwAuthenticate).Scheme);
        Assert.True(anonymous.Headers.CacheControl?.NoStore);

        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    [Fact]
    public async Task BookingMilestones_PreservesMissingTimestampsAndRejectsMalformedId()
    {
        var booking = CreateBooking();
        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, false)), booking);
        var token = CreateToken();
        using var response = await SendAsync(host, token, MilestonesPath(booking.Id));
        var json = await ReadMilestonesAsync(response, booking.Id);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("workConfirmedAtUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("completedAtUtc").ValueKind);

        using var malformed = await SendAsync(host, token, "/api/nearfix/bookings/not-a-guid/milestones");
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Empty(await malformed.Content.ReadAsStringAsync());
        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    private static async Task AssertMilestonesHiddenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    private static string MilestonesPath(Guid id) => $"/api/nearfix/bookings/{id}/milestones";

    private static async Task<JsonElement> ReadMilestonesAsync(HttpResponseMessage response, Guid bookingId)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "bookingId", "completedAtUtc", "workConfirmedAtUtc" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(bookingId, json.RootElement.GetProperty("bookingId").GetGuid());
        return json.RootElement.Clone();
    }
}

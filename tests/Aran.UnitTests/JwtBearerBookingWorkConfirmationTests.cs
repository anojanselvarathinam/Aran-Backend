using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Fact]
    public async Task WorkConfirmation_OverlappingAndRepeatedRequestsPreserveFirstSavedTimestamp()
    {
        var booking = NewWorkFixture();
        var pause = new PauseFirstConfirmation();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            mapWorkConfirmation: true, workInterceptor: pause);
        var token = CreateToken();
        var first = PutWorkConfirmationAsync(host, booking.Id, token);
        DateTimeOffset? winner;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var second = await PutWorkConfirmationAsync(host, booking.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
            winner = (await ReadBookingAsync(host, booking.Id)).WorkConfirmedAtUtc;
            Assert.NotNull(winner);
            Assert.Equal(TimeSpan.Zero, winner.Value.Offset);
            Assert.NotEqual(DateTimeOffset.UnixEpoch, winner.Value);
        }
        finally
        {
            pause.Resume.TrySetResult();
            using var response = await first;
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        await AssertWorkStateAsync(host, booking, winner);
        using var repeat = await PutWorkConfirmationAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        await AssertWorkStateAsync(host, booking, winner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task WorkConfirmation_ChallengesMissingOrInvalidCredentials(string? invalid)
    {
        var booking = NewWorkFixture();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapWorkConfirmation: true);
        using var response = await PutWorkConfirmationAsync(host, booking.Id, invalid is null ? null : CreateToken(invalid));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        await AssertWorkStateAsync(host, booking, null);
    }

    [Fact]
    public async Task WorkConfirmation_ConcealsMissingAndInaccessibleBookings()
    {
        var booking = NewWorkFixture();
        var token = CreateToken();
        await using var owner = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapWorkConfirmation: true);
        using var missing = await PutWorkConfirmationAsync(owner, Guid.NewGuid(), token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertWorkStateAsync(owner, booking, null);

        BookingActor?[] denied = [null, new(Guid.NewGuid(), BookingActorRole.Customer),
            new(booking.ProviderId, BookingActorRole.Provider), new(Guid.NewGuid(), BookingActorRole.Provider),
            new(booking.CustomerId, BookingActorRole.Provider)];
        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapWorkConfirmation: true);
            using var response = await PutWorkConfirmationAsync(host, booking.Id, token);
            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertWorkStateAsync(host, booking, null);
        }
    }

    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.ProviderConfirmed)]
    [InlineData(BookingStatus.OnTheWay)]
    [InlineData(BookingStatus.Completed)]
    public async Task WorkConfirmation_RejectsWrongStageWithoutWriting(string status)
    {
        var booking = NewWorkFixture();
        booking.Status = status;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapWorkConfirmation: true);
        using var response = await PutWorkConfirmationAsync(host, booking.Id, CreateToken());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertWorkStateAsync(host, booking, null);
    }

    private static Booking NewWorkFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.SelectedPaymentMethod = PaymentMethod.Cash;
        return booking;
    }

    private static async Task AssertWorkStateAsync(WebApplication host, Booking expected, DateTimeOffset? confirmedAt)
    {
        var saved = await ReadBookingAsync(host, expected.Id);
        Assert.Equal(confirmedAt, saved.WorkConfirmedAtUtc);
        Assert.Equal((expected.Status, expected.SelectedPaymentMethod, expected.CashAcknowledgedAtUtc, expected.CompletedAtUtc),
            (saved.Status, saved.SelectedPaymentMethod, saved.CashAcknowledgedAtUtc, saved.CompletedAtUtc));
        Assert.Equal((expected.CustomerId, expected.ProviderId, expected.CategoryId, expected.ServiceName,
            expected.ServiceAreaKey, expected.RequestedAt, expected.CreatedAtUtc),
            (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName,
            saved.ServiceAreaKey, saved.RequestedAt, saved.CreatedAtUtc));
    }

    private static async Task<HttpResponseMessage> PutWorkConfirmationAsync(WebApplication host, Guid id, string? token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id}/work-confirmation")
        {
            Content = JsonContent.Create(new { workConfirmedAtUtc = DateTimeOffset.UnixEpoch })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class PauseFirstConfirmation : SaveChangesInterceptor
    {
        private int _paused;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Booking>().Any(entry => entry.State == EntityState.Modified) &&
                Interlocked.Exchange(ref _paused, 1) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}

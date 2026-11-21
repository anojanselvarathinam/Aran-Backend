using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Payments;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Fact]
    public async Task Completion_OverlappingAndRepeatedRequestsPreserveFirstSavedTimestamp()
    {
        var booking = NewCompletionFixture();
        var pause = new PauseFirstConfirmation();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            mapCompletion: true, workInterceptor: pause);
        var token = CreateToken();
        var first = PutCompletionAsync(host, booking.Id, token);
        DateTimeOffset? winner;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var second = await PutCompletionAsync(host, booking.Id, token);
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
            winner = (await ReadBookingAsync(host, booking.Id)).CompletedAtUtc;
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

        await AssertCompletionStateAsync(host, booking, winner);
        using var repeat = await PutCompletionAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        await AssertCompletionStateAsync(host, booking, winner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task Completion_ChallengesMissingOrInvalidCredentials(string? invalid)
    {
        var booking = NewCompletionFixture();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapCompletion: true);
        using var response = await PutCompletionAsync(host, booking.Id, invalid is null ? null : CreateToken(invalid));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertCompletionStateAsync(host, booking, null);
    }

    [Fact]
    public async Task Completion_ConcealsMissingAndInaccessibleBookings()
    {
        var booking = NewCompletionFixture();
        var token = CreateToken();
        await using var owner = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapCompletion: true);
        using var missing = await PutCompletionAsync(owner, Guid.NewGuid(), token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertCompletionStateAsync(owner, booking, null);

        BookingActor?[] denied = [null, new(Guid.NewGuid(), BookingActorRole.Customer),
            new(booking.ProviderId, BookingActorRole.Provider), new(booking.CustomerId, BookingActorRole.Provider)];
        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking, mapCompletion: true);
            using var response = await PutCompletionAsync(host, booking.Id, token);
            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsStringAsync());
            await AssertCompletionStateAsync(host, booking, null);
        }
    }

    [Theory]
    [InlineData("stage")]
    [InlineData("method")]
    [InlineData("work")]
    [InlineData("cash")]
    public async Task Completion_RejectsMissingPrerequisitesWithoutWriting(string missing)
    {
        var booking = NewCompletionFixture();
        switch (missing)
        {
            case "stage": booking.Status = BookingStatus.OnTheWay; break;
            case "method": booking.SelectedPaymentMethod = null; break;
            case "work": booking.WorkConfirmedAtUtc = null; break;
            case "cash": booking.CashAcknowledgedAtUtc = null; break;
        }
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapCompletion: true);
        using var response = await PutCompletionAsync(host, booking.Id, CreateToken());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertCompletionStateAsync(host, booking, null);
    }

    [Fact]
    public async Task Completion_OnlineDemoNeedsNoCheckoutOrCashAcknowledgment()
    {
        var booking = NewCompletionFixture();
        booking.SelectedPaymentMethod = PaymentMethod.OnlineDemo;
        booking.CashAcknowledgedAtUtc = null;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapCompletion: true);

        using var response = await PutCompletionAsync(host, booking.Id, CreateToken());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var timestamp = (await ReadBookingAsync(host, booking.Id)).CompletedAtUtc;
        Assert.NotNull(timestamp);
        Assert.Equal(TimeSpan.Zero, timestamp.Value.Offset);
        await AssertCompletionStateAsync(host, booking, timestamp);
    }

    [Fact]
    public async Task Completion_ReloadRejectsACompetingChangeThatRemovesAPrerequisite()
    {
        var booking = NewCompletionFixture();
        var pause = new PauseFirstConfirmation();
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            mapCompletion: true, workInterceptor: pause);
        var pending = PutCompletionAsync(host, booking.Id, CreateToken());
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var scope = host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            var latest = await context.Bookings.SingleAsync(row => row.Id == booking.Id);
            latest.CashAcknowledgedAtUtc = null;
            await context.SaveChangesAsync();
            booking.CashAcknowledgedAtUtc = null;
        }
        finally
        {
            pause.Resume.TrySetResult();
            using var rejected = await pending;
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        await AssertCompletionStateAsync(host, booking, null);
    }

    [Fact]
    public async Task Completion_DeniesAnotherCustomersBookingEvenWhenProviderIsShared()
    {
        var booking = NewCompletionFixture();
        var otherBooking = NewCompletionFixture();
        otherBooking.ProviderId = booking.ProviderId;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking, mapCompletion: true);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            context.Bookings.Add(otherBooking);
            await context.SaveChangesAsync();
        }

        var token = CreateToken();
        using var denied = await PutCompletionAsync(host, otherBooking.Id, token);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Empty(await denied.Content.ReadAsStringAsync());
        await AssertCompletionStateAsync(host, otherBooking, otherBooking.CompletedAtUtc);

        using var allowed = await PutCompletionAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
    }

    [Fact]
    public async Task Completion_RejectsMissingWorkConfirmationAfterSuccessfulDemoCheckout()
    {
        var booking = NewCompletionFixture();
        booking.SelectedPaymentMethod = PaymentMethod.OnlineDemo;
        booking.WorkConfirmedAtUtc = null;
        booking.CashAcknowledgedAtUtc = null;
        await using var host = await CreateTestHostAsync(PaymentCustomer(booking), booking,
            mapDemoCheckout: true, mapCompletion: true);
        var token = CreateToken();

        using var checkout = await PostDemoCheckoutAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        await AssertCompletionStateAsync(host, booking, null);

        using var completion = await PutCompletionAsync(host, booking.Id, token);
        Assert.Equal(HttpStatusCode.BadRequest, completion.StatusCode);
        await AssertCompletionStateAsync(host, booking, null);
    }

    private static Booking NewCompletionFixture()
    {
        var booking = CreateBooking();
        booking.Status = BookingStatus.WorkFinished;
        booking.SelectedPaymentMethod = PaymentMethod.Cash;
        booking.WorkConfirmedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1);
        booking.CashAcknowledgedAtUtc = DateTimeOffset.UnixEpoch.AddDays(2);
        return booking;
    }

    private static async Task AssertCompletionStateAsync(WebApplication host, Booking expected, DateTimeOffset? confirmedAt)
    {
        var saved = await ReadBookingAsync(host, expected.Id);
        Assert.Equal(confirmedAt, saved.CompletedAtUtc);
        Assert.Equal((confirmedAt.HasValue ? BookingStatus.Completed : expected.Status, expected.SelectedPaymentMethod, expected.CashAcknowledgedAtUtc, expected.WorkConfirmedAtUtc),
            (saved.Status, saved.SelectedPaymentMethod, saved.CashAcknowledgedAtUtc, saved.WorkConfirmedAtUtc));
        Assert.Equal((expected.CustomerId, expected.ProviderId, expected.CategoryId, expected.ServiceName,
            expected.ServiceAreaKey, expected.RequestedAt, expected.CreatedAtUtc),
            (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName,
            saved.ServiceAreaKey, saved.RequestedAt, saved.CreatedAtUtc));
    }

    private static async Task<HttpResponseMessage> PutCompletionAsync(WebApplication host, Guid id, string? token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id}/completion")
        {
            Content = JsonContent.Create(new { completedAtUtc = DateTimeOffset.UnixEpoch, workConfirmedAtUtc = DateTimeOffset.UnixEpoch, cashAcknowledgedAtUtc = DateTimeOffset.UnixEpoch })
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}

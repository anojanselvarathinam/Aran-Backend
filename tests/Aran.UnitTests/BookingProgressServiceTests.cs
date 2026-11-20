using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingProgressServiceTests
{
    private readonly Booking _booking = new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        ServiceName = "Leak repair",
        ServiceAreaKey = "area-a",
        RequestedAt = new DateTimeOffset(2030, 1, 2, 15, 30, 0, TimeSpan.FromHours(5.5))
    };

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);
    private BookingActor Provider => new(_booking.ProviderId, BookingActorRole.Provider);

    [Fact]
    public void Read_AllowsCustomerAndAssignedProviderAndExposesOnlySummaryFields()
    {
        var summary = BookingProgressService.Read(_booking, Customer);

        Assert.Equal(summary, BookingProgressService.Read(_booking, Provider));
        Assert.Equal(_booking.Id, summary.BookingId);
        Assert.Equal(_booking.ServiceName, summary.ServiceName);
        Assert.True(_booking.RequestedAt.EqualsExact(summary.RequestedAt));
        Assert.Equal("Pending provider confirmation", summary.Status);
        Assert.Equal("pending", _booking.Status);

        var json = JsonSerializer.SerializeToElement(summary, JsonSerializerOptions.Web);
        Assert.Equal(new[] { "bookingId", "requestedAt", "serviceName", "status" },
            json.EnumerateObject().Select(property => property.Name).Order());
    }

    [Fact]
    public void Read_DeniesUnrelatedActorsAndParticipantIdsInTheWrongRole()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Read(_booking, new BookingActor(Guid.NewGuid(), BookingActorRole.Customer)));
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Read(_booking, new BookingActor(Guid.NewGuid(), BookingActorRole.Provider)));
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Read(_booking, new BookingActor(Customer.Id, BookingActorRole.Provider)));
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Read(_booking, new BookingActor(Provider.Id, BookingActorRole.Customer)));
    }

    [Fact]
    public void Advance_FollowsTheProgressSequence()
    {
        AdvanceAndCheck(BookingStatus.ProviderConfirmed, "Provider Confirmed");
        AdvanceAndCheck(BookingStatus.OnTheWay, "On the Way");
        AdvanceAndCheck(BookingStatus.WorkFinished, "Work Finished");
    }

    [Fact]
    public void Advance_DeniesCustomerAndUnassignedProvider()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Advance(_booking, Customer, BookingStatus.ProviderConfirmed));
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Advance(_booking,
                new BookingActor(Guid.NewGuid(), BookingActorRole.Provider), BookingStatus.ProviderConfirmed));
        Assert.Throws<UnauthorizedAccessException>(() =>
            BookingProgressService.Advance(_booking,
                new BookingActor(Provider.Id, BookingActorRole.Customer), BookingStatus.ProviderConfirmed));

        Assert.Equal(BookingStatus.Pending, _booking.Status);
    }

    [Fact]
    public void Advance_RejectsSkippedBackwardAndRepeatedStepsWithoutChangingStatus()
    {
        RejectTransition(BookingStatus.OnTheWay, BookingStatus.Pending);
        BookingProgressService.Advance(_booking, Provider, BookingStatus.ProviderConfirmed);

        RejectTransition(BookingStatus.WorkFinished, BookingStatus.ProviderConfirmed);
        RejectTransition(BookingStatus.Pending, BookingStatus.ProviderConfirmed);
        RejectTransition(BookingStatus.ProviderConfirmed, BookingStatus.ProviderConfirmed);
    }

    [Fact]
    public void Advance_WorkFinishedRemainsDistinctFromCompleted()
    {
        BookingProgressService.Advance(_booking, Provider, BookingStatus.ProviderConfirmed);
        BookingProgressService.Advance(_booking, Provider, BookingStatus.OnTheWay);
        BookingProgressService.Advance(_booking, Provider, BookingStatus.WorkFinished);

        RejectTransition("completed", BookingStatus.WorkFinished);
        Assert.Equal("Work Finished", BookingProgressService.Read(_booking, Customer).Status);
    }

    private void AdvanceAndCheck(string nextStatus, string displayStatus)
    {
        BookingProgressService.Advance(_booking, Provider, nextStatus);

        Assert.Equal(nextStatus, _booking.Status);
        Assert.Equal(displayStatus, BookingProgressService.Read(_booking, Customer).Status);
    }

    private void RejectTransition(string nextStatus, string currentStatus)
    {
        Assert.Throws<InvalidOperationException>(() =>
            BookingProgressService.Advance(_booking, Provider, nextStatus));
        Assert.Equal(currentStatus, _booking.Status);
    }
}

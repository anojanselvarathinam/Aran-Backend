using System.Text.Json;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingChatServiceTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
    private readonly Booking _booking = new() { CustomerId = Guid.NewGuid(), ProviderId = Guid.NewGuid() };
    private readonly BookingChatService _chat = new(new FixedClock(Now));

    private BookingActor Customer => new(_booking.CustomerId, BookingActorRole.Customer);
    private BookingActor Provider => new(_booking.ProviderId, BookingActorRole.Provider);

    [Fact]
    public void CreateAndRead_AllowBothParticipantsWithoutChangingStatus()
    {
        var customerMessage = _chat.Create(_booking, Customer, "Can you inspect the leak?");
        var providerMessage = _chat.Create(_booking, Provider, "I can inspect it.");

        Assert.NotEqual(customerMessage.Id, providerMessage.Id);
        Assert.Equal(Customer.Id, customerMessage.SenderId);
        Assert.Equal(Provider.Id, providerMessage.SenderId);
        Assert.Equal("Can you inspect the leak?", customerMessage.Text);

        BookingChatMessage[] messages = [customerMessage, providerMessage];
        Assert.All(messages, message =>
        {
            Assert.NotEqual(Guid.Empty, message.Id);
            Assert.Equal(_booking.Id, message.BookingId);
            Assert.True(Now.EqualsExact(message.CreatedAtUtc));
        });
        Assert.Equal(messages, BookingChatService.Read(_booking, Customer, messages));
        Assert.Equal(messages, BookingChatService.Read(_booking, Provider, messages));
        Assert.Equal(BookingStatus.Pending, _booking.Status);

        var json = JsonSerializer.SerializeToElement(customerMessage, JsonSerializerOptions.Web);
        Assert.Equal(new[] { "bookingId", "createdAtUtc", "id", "senderId", "text" },
            json.EnumerateObject().Select(property => property.Name).Order());
    }

    [Fact]
    public void CreateAndRead_DenyUnrelatedUsersAndParticipantsInTheWrongRole()
    {
        BookingActor[] denied =
        [
            new(Guid.NewGuid(), BookingActorRole.Customer),
            new(Guid.NewGuid(), BookingActorRole.Provider),
            new(Customer.Id, BookingActorRole.Provider),
            new(Provider.Id, BookingActorRole.Customer)
        ];

        Assert.All(denied, actor =>
        {
            Assert.Throws<UnauthorizedAccessException>(() => _chat.Create(_booking, actor, "Hello"));
            Assert.Throws<UnauthorizedAccessException>(() => BookingChatService.Read(_booking, actor, []));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\n")]
    public void Create_RejectsBlankText(string? text)
    {
        Assert.ThrowsAny<ArgumentException>(() => _chat.Create(_booking, Customer, text));
    }

    [Fact]
    public void Create_EnforcesMaximumLengthAndPreservesPlainText()
    {
        var atLimit = "<test>".PadRight(BookingChatService.MaxMessageLength);

        Assert.Equal(atLimit, _chat.Create(_booking, Customer, atLimit).Text);
        Assert.Throws<ArgumentOutOfRangeException>("text", () => _chat.Create(_booking, Customer, atLimit + "x"));
    }

    [Fact]
    public void Read_ExcludesOtherBookingsAndOrdersMessagesOldestFirst()
    {
        var latest = _chat.Create(_booking, Provider, "Latest");
        var earliest = _chat.Create(_booking, Customer, "Earliest") with { CreatedAtUtc = Now.AddMinutes(-2) };
        var middle = _chat.Create(_booking, Provider, "Middle") with { CreatedAtUtc = Now.AddMinutes(-1) };
        var otherBooking = new Booking { CustomerId = Customer.Id, ProviderId = Provider.Id };
        var unrelated = _chat.Create(otherBooking, Customer, "Other booking");

        var results = BookingChatService.Read(_booking, Customer, [latest, unrelated, middle, earliest]);

        Assert.Equal(new[] { earliest, middle, latest }, results);
    }

    [Fact]
    public void Read_ReturnsEmptyConversationForAuthorizedParticipant()
    {
        Assert.Empty(BookingChatService.Read(_booking, Provider, []));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

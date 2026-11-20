using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingServiceTests
{
    private const string ServiceName = "Leak repair";
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid ProviderId = Guid.NewGuid();
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly ResolvedServiceArea Area = new("area-a");
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Future = Now.AddHours(1).ToOffset(TimeSpan.FromHours(5.5));

    private readonly BookingService _service = new(new FixedClock(Now));

    [Fact]
    public void CreatePendingBooking_CreatesPendingBookingWithUtcCreationTime()
    {
        var booking = _service.CreatePendingBooking(CustomerId, CreateRequest(), CreateProfile());

        Assert.NotEqual(Guid.Empty, booking.Id);
        Assert.Equal(CustomerId, booking.CustomerId);
        Assert.Equal(ProviderId, booking.ProviderId);
        Assert.Equal(CategoryId, booking.CategoryId);
        Assert.Equal(ServiceName, booking.ServiceName);
        Assert.Equal(Area.Key, booking.ServiceAreaKey);
        Assert.True(Future.EqualsExact(booking.RequestedAt));
        Assert.True(Now.EqualsExact(booking.CreatedAtUtc));
        Assert.Equal("pending", booking.Status);
    }

    [Fact]
    public void CreatePendingBooking_GeneratesDistinctIds()
    {
        var request = CreateRequest();
        var profile = CreateProfile();

        var first = _service.CreatePendingBooking(CustomerId, request, profile);
        var second = _service.CreatePendingBooking(CustomerId, request, profile);

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(Guid.Empty, second.Id);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void CreatePendingBooking_RejectsMissingOrEmptyInputs()
    {
        var profile = CreateProfile();

        Assert.Throws<ArgumentException>("customerId",
            () => _service.CreatePendingBooking(Guid.Empty, CreateRequest(), profile));
        Assert.Throws<ArgumentNullException>("request",
            () => _service.CreatePendingBooking(CustomerId, null!, profile));
        Assert.Throws<ArgumentNullException>("providerId",
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(omit: nameof(CreateBookingRequest.ProviderId)), profile));
        Assert.Throws<ArgumentException>("providerId",
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(providerId: Guid.Empty), profile));
        Assert.Throws<ArgumentNullException>("categoryId",
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(omit: nameof(CreateBookingRequest.CategoryId)), profile));
        Assert.Throws<ArgumentException>("categoryId",
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(categoryId: Guid.Empty), profile));
        Assert.Throws<ArgumentNullException>(nameof(CreateBookingRequest.ServiceName),
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(omit: nameof(CreateBookingRequest.ServiceName)), profile));
        Assert.Throws<ArgumentException>(nameof(CreateBookingRequest.ServiceName),
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(serviceName: " "), profile));
        Assert.Throws<ArgumentNullException>(nameof(CreateBookingRequest.ServiceAreaKey),
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(omit: nameof(CreateBookingRequest.ServiceAreaKey)), profile));
        Assert.Throws<ArgumentException>(nameof(CreateBookingRequest.ServiceAreaKey),
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(areaKey: ""), profile));
        Assert.Throws<ArgumentException>(nameof(CreateBookingRequest.RequestedAt),
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(omit: nameof(CreateBookingRequest.RequestedAt)), profile));
    }

    [Fact]
    public void CreatePendingBooking_RejectsIneligibleProviderOrService()
    {
        var profile = CreateProfile();

        Assert.Throws<InvalidOperationException>(
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(), null));
        Assert.Throws<InvalidOperationException>(
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(providerId: Guid.NewGuid()), profile));
        Assert.Throws<InvalidOperationException>(
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(categoryId: Guid.NewGuid()), profile));
        Assert.Throws<InvalidOperationException>(
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(areaKey: "area-b"), profile));
        Assert.Throws<InvalidOperationException>(
            () => _service.CreatePendingBooking(CustomerId, CreateRequest(serviceName: "Drain cleaning"), profile));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void CreatePendingBooking_RejectsRequestedTimeAtOrBeforeNow(int minutesFromNow)
    {
        var requestedAt = Now.AddMinutes(minutesFromNow).ToOffset(TimeSpan.FromHours(5.5));
        var request = CreateRequest(requestedAt: requestedAt);

        Assert.Throws<ArgumentOutOfRangeException>(nameof(CreateBookingRequest.RequestedAt),
            () => _service.CreatePendingBooking(CustomerId, request, CreateProfile()));
    }

    private static CreateBookingRequest CreateRequest(
        Guid? providerId = null,
        Guid? categoryId = null,
        string? serviceName = null,
        string? areaKey = null,
        DateTimeOffset? requestedAt = null,
        string? omit = null) =>
        new()
        {
            ProviderId = omit == nameof(CreateBookingRequest.ProviderId) ? null : providerId ?? ProviderId,
            CategoryId = omit == nameof(CreateBookingRequest.CategoryId) ? null : categoryId ?? CategoryId,
            ServiceName = omit == nameof(CreateBookingRequest.ServiceName) ? null : serviceName ?? ServiceName,
            ServiceAreaKey = omit == nameof(CreateBookingRequest.ServiceAreaKey) ? null : areaKey ?? Area.Key,
            RequestedAt = omit == nameof(CreateBookingRequest.RequestedAt) ? null : requestedAt ?? Future
        };

    private static ProviderProfileInput CreateProfile() =>
        new(new ProviderCandidate(ProviderId, [CategoryId], [Area]), "Example Provider", [ServiceName]);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

using System;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed class BookingService
{
    private readonly TimeProvider _timeProvider;

    public BookingService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Creates an unsaved pending request. The caller supplies the customer ID from trusted
    /// backend context and the provider profile from backend eligibility data.
    /// A valid requested time does not establish provider availability.
    /// </summary>
    internal Booking CreatePendingBooking(
        Guid customerId,
        CreateBookingRequest request,
        ProviderProfileInput? providerProfile)
    {
        if (customerId == Guid.Empty)
            throw new ArgumentException("Customer ID is required.", nameof(customerId));

        ArgumentNullException.ThrowIfNull(request);
        var serviceName = request.ServiceName;
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName, nameof(request.ServiceName));
        var areaKey = request.ServiceAreaKey;
        ArgumentException.ThrowIfNullOrWhiteSpace(areaKey, nameof(request.ServiceAreaKey));

        if (request.RequestedAt is not DateTimeOffset requestedAt)
            throw new ArgumentException("Requested date and time are required.", nameof(request.RequestedAt));

        var createdAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        if (requestedAt <= createdAtUtc)
            throw new ArgumentOutOfRangeException(nameof(request.RequestedAt), "Requested date and time must be in the future.");

        var eligibleProfile = ProviderProfileLookup.Find(
            request.ProviderId, request.CategoryId, new ResolvedServiceArea(areaKey), providerProfile);
        if (eligibleProfile is null || !eligibleProfile.OfferedServices.Contains(serviceName, StringComparer.Ordinal))
            throw new InvalidOperationException("The selected provider is not eligible for this service and area.");

        return new Booking
        {
            CustomerId = customerId,
            ProviderId = eligibleProfile.ProviderId,
            CategoryId = request.CategoryId!.Value,
            ServiceName = serviceName,
            ServiceAreaKey = areaKey,
            RequestedAt = requestedAt,
            RequestedAtOffsetMinutes = (short)requestedAt.Offset.TotalMinutes,
            CreatedAtUtc = createdAtUtc
        };
    }
}

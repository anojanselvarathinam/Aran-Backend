using System;
using Aran.Api.Modules.NearFix.Payments;

namespace Aran.Api.Modules.NearFix.Bookings.Models;

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid CategoryId { get; set; }
    public string ServiceName { get; set; } = string.Empty;
    public string ServiceAreaKey { get; set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; set; }
    internal short? RequestedAtOffsetMinutes { get; set; }
    public string Status { get; set; } = BookingStatus.Pending;
    internal PaymentMethod? SelectedPaymentMethod { get; set; }

    internal DateTimeOffset? WorkConfirmedAtUtc { get; set; }

    internal DateTimeOffset? CashAcknowledgedAtUtc { get; set; }

    internal DateTimeOffset? CompletedAtUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

internal static class BookingStatus
{
    public const string Pending = "pending";
    public const string ProviderConfirmed = "provider_confirmed";
    public const string OnTheWay = "on_the_way";
    public const string WorkFinished = "work_finished";
    public const string Completed = "completed";
}

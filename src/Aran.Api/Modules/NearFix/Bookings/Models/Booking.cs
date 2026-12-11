namespace Aran.Api.Modules.NearFix.Bookings.Models;

public static class BookingStatuses
{
    public const string Pending = "Pending";
    public const string Accepted = "Accepted";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public const string Expired = "Expired";
    public const string Terminated = "Terminated";
}

public static class BookingTypes
{
    public const string Legacy = "Legacy";
    public const string Advance = "Advance";
    public const string SameDay = "SameDay";
    public const string Instant = "Instant";
}

/// <summary>
/// How long a provider has to answer a pending request. Next-day (Advance) requests get a
/// provider reminder at 60 minutes, a customer Resend/Close notice at 75 minutes and close at
/// 90 minutes. Instant and same-day requests close after 5 and 15 minutes.
/// </summary>
public static class BookingResponseWindow
{
    public const int MaxResends = 1;
    public static readonly TimeSpan AdvanceReminder = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan AdvanceCustomerNotice = TimeSpan.FromMinutes(75);
    public static readonly TimeSpan Advance = TimeSpan.FromMinutes(90);
    public static readonly TimeSpan SameDay = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Instant = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Legacy = TimeSpan.FromHours(24);
    public static readonly TimeSpan Shortest = Instant;

    public static DateTime SentAt(Booking booking) => booking.RequestSentAtUtc ?? booking.CreatedAtUtc;

    public static TimeSpan For(string bookingType) => bookingType switch
    {
        BookingTypes.Instant => Instant,
        BookingTypes.SameDay => SameDay,
        BookingTypes.Advance => Advance,
        _ => Legacy
    };

    public static DateTime ExpiresAt(Booking booking) => SentAt(booking).Add(For(booking.BookingType));

    public static bool IsDue(Booking booking, DateTime now)
        => booking.Status == BookingStatuses.Pending && ExpiresAt(booking) <= now;

    public static string ExpiryReason(string bookingType) => bookingType == BookingTypes.Legacy
        ? "Pending request expired after 24 hours."
        : "The provider did not respond in time.";
}

public sealed class Booking
{
    public Guid BookingId { get; set; }
    public Guid CustomerUserId { get; set; }
    public Guid ProviderId { get; set; }
    public Guid ServiceId { get; set; }
    public decimal? AgreedLabourChargeLkr { get; set; }
    public Guid? LabourPriceVersionId { get; set; }
    public string WorkDescription { get; set; } = string.Empty;
    public double CustomerLatitude { get; set; }
    public double CustomerLongitude { get; set; }
    public DateTime PreferredAtUtc { get; set; }
    public string BookingType { get; set; } = BookingTypes.Advance;
    public DateTime? CancellationDeadlineAtUtc { get; set; }
    public DateTime? CancellationReminderAtUtc { get; set; }
    public DateTime? CancellationReminderSentAtUtc { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public bool ArrivalVerified { get; set; }
    public bool TransportChargeEligible { get; set; }
    public decimal? AgreedTransportRateLkrPerKm { get; set; }
    public Guid? TransportRateConsentVersion { get; set; }
    public decimal? AgreedDistanceKm { get; set; }
    public decimal? AgreedTransportChargeLkr { get; set; }
    public string Status { get; set; } = BookingStatuses.Pending;
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public DateTime? RejectedAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public DateTime? ExpiredAtUtc { get; set; }
    public DateTime? TerminatedAtUtc { get; set; }
    // Provider response window; restarts when the customer resends the request.
    public DateTime? RequestSentAtUtc { get; set; }
    public DateTime? ResponseReminderSentAtUtc { get; set; }
    public DateTime? NoResponseNoticeSentAtUtc { get; set; }
    public int ResendCount { get; set; }
    public Infrastructure.Persistence.Entities.User Customer { get; set; } = null!;
    public Providers.Provider Provider { get; set; } = null!;
    public ServiceCategories.ServiceCatalogEntry Service { get; set; } = null!;
}

public static class CancellationRequestStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}

public static class CancellationRequestRoles
{
    public const string Customer = "Customer";
    public const string Provider = "Provider";
}

/// <summary>A cancellation asked for after the deadline or after arrival; an Admin decides it.</summary>
public sealed class BookingCancellationCase
{
    public Guid RequestId { get; set; }
    public Guid BookingId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string RequesterRole { get; set; } = CancellationRequestRoles.Customer;
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = CancellationRequestStatuses.Pending;
    public string? AdminNote { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Booking Booking { get; set; } = null!;
}

public sealed class BookingMessage
{
    public Guid MessageId { get; set; }
    public Guid BookingId { get; set; }
    public Guid SenderUserId { get; set; }
    public string Content { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Booking Booking { get; set; } = null!;
    public Infrastructure.Persistence.Entities.User Sender { get; set; } = null!;
}

public sealed class BookingStatusHistory
{
    public Guid HistoryId { get; set; }
    public Guid BookingId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Booking Booking { get; set; } = null!;
    public Infrastructure.Persistence.Entities.User? Actor { get; set; }
}

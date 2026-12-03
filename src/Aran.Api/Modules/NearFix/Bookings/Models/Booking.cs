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
    public Infrastructure.Persistence.Entities.User Customer { get; set; } = null!;
    public Providers.Provider Provider { get; set; } = null!;
    public ServiceCategories.ServiceCatalogEntry Service { get; set; } = null!;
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

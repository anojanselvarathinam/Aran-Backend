using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.Bookings.DTOs;

public sealed class BookingWriteRequest
{
    [Required] public Guid? ProviderId { get; init; }
    [Required] public Guid? ServiceId { get; init; }
    [Required, StringLength(2000, MinimumLength = 1)] public string? WorkDescription { get; init; }
    [Required, Range(-90, 90)] public double? CustomerLatitude { get; init; }
    [Required, Range(-180, 180)] public double? CustomerLongitude { get; init; }
    public DateTime? PreferredAtUtc { get; init; }
    public string? BookingType { get; init; }
    public Guid? TransportRateConsentVersion { get; init; }
    public decimal? VisibleLabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
}

public sealed record BookingResponse(Guid BookingId, Guid CustomerUserId, Guid ProviderId, Guid ServiceId,
    string WorkDescription, double CustomerLatitude, double CustomerLongitude, DateTime PreferredAtUtc,
    string Status, string? Reason, DateTime CreatedAtUtc, DateTime UpdatedAtUtc,
    DateTime? AcceptedAtUtc, DateTime? RejectedAtUtc, DateTime? CancelledAtUtc, DateTime? ExpiredAtUtc,
    string BookingType, DateTime? CancellationDeadlineAtUtc, DateTime? CancellationReminderAtUtc,
    Guid? CancelledByUserId, bool ArrivalVerified, bool TransportChargeEligible,
    decimal? AgreedTransportRateLkrPerKm, Guid? TransportRateConsentVersion,
    decimal? AgreedDistanceKm, decimal? AgreedTransportChargeLkr,
    DateTime? TerminatedAtUtc = null)
{
    public decimal? AgreedLabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
    /// <summary>Display names resolved for read/list responses so clients need no extra lookups.</summary>
    public string? ServiceName { get; init; }
    public string? ProviderName { get; init; }
    public string? CustomerName { get; init; }
    /// <summary>The other participant's mobile number (customer sees provider's, provider sees customer's).
    /// Shared only while the booking is Accepted and its job has not started; null otherwise.</summary>
    public string? ContactPhone { get; init; }
    /// <summary>When a pending request closes if the provider does not answer.</summary>
    public DateTime? ResponseDeadlineAtUtc { get; init; }
    /// <summary>Set once the customer was told the provider has not replied (next-day bookings).</summary>
    public DateTime? NoResponseNoticeSentAtUtc { get; init; }
    public int ResendCount { get; init; }
    public bool CanResend { get; init; }
}

public sealed record CancellationRequestResponse(Guid RequestId, Guid BookingId, string RequesterRole,
    string Reason, string Status, string? AdminNote, DateTime CreatedAtUtc, DateTime? DecidedAtUtc);
public sealed record AdminCancellationRequestItem(CancellationRequestResponse Request, string BookingType,
    string BookingStatus, string? JobStatus, DateTime PreferredAtUtc, DateTime? CancellationDeadlineAtUtc,
    bool ArrivalVerified, string? CustomerName, string? ProviderName, string? ServiceName);
public sealed record CancellationRequestPage(AdminCancellationRequestItem[] Items, int Page, int PageSize,
    long TotalCount);
public sealed class CancellationDecisionRequest
{
    [Required, StringLength(1000, MinimumLength = 3)] public string? Note { get; init; }
}

public sealed record BookingPage(BookingResponse[] Items, int Page, int PageSize);
public sealed record BookingDashboard(int Pending, int Accepted, int Rejected, int Cancelled, int Expired,
    int Terminated = 0);
public sealed class BookingReasonRequest
{
    [Required, StringLength(1000, MinimumLength = 3)] public string? Reason { get; init; }
}
public sealed class BookingCancellationRequest
{
    public string? Reason { get; init; }
}
public sealed class BookingMessageRequest
{
    [Required, StringLength(2000, MinimumLength = 1)] public string? Content { get; init; }
}
public sealed record BookingMessageResponse(Guid MessageId, Guid BookingId, Guid SenderUserId,
    string Content, bool IsRead, DateTime? ReadAtUtc, DateTime CreatedAtUtc);
public sealed record BookingHistoryResponse(Guid HistoryId, Guid BookingId, string? PreviousStatus,
    string NewStatus, Guid? ActorUserId, string? Reason, DateTime CreatedAtUtc);
public sealed record BookingStatusResponse(Guid BookingId, string Status, DateTime UpdatedAtUtc);

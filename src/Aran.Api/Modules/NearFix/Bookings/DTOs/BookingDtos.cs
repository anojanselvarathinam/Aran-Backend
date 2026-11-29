using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.Bookings.DTOs;

public sealed class BookingWriteRequest
{
    [Required] public Guid? ProviderId { get; init; }
    [Required] public Guid? ServiceId { get; init; }
    [Required, StringLength(2000, MinimumLength = 1)] public string? WorkDescription { get; init; }
    [Required, Range(-90, 90)] public double? CustomerLatitude { get; init; }
    [Required, Range(-180, 180)] public double? CustomerLongitude { get; init; }
    [Required] public DateTime? PreferredAtUtc { get; init; }
}

public sealed record BookingResponse(Guid BookingId, Guid CustomerUserId, Guid ProviderId, Guid ServiceId,
    string WorkDescription, double CustomerLatitude, double CustomerLongitude, DateTime PreferredAtUtc,
    string Status, string? Reason, DateTime CreatedAtUtc, DateTime UpdatedAtUtc,
    DateTime? AcceptedAtUtc, DateTime? RejectedAtUtc, DateTime? CancelledAtUtc, DateTime? ExpiredAtUtc);

public sealed record BookingPage(BookingResponse[] Items, int Page, int PageSize);
public sealed record BookingDashboard(int Pending, int Accepted, int Rejected, int Cancelled, int Expired);
public sealed class BookingReasonRequest
{
    [Required, StringLength(1000, MinimumLength = 3)] public string? Reason { get; init; }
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

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Aran.Api.DTOs;

[JsonConverter(typeof(JsonStringEnumConverter<NotificationModule>))]
public enum NotificationModule { Shared, NearFix, RescueLink }

[JsonConverter(typeof(JsonStringEnumConverter<NotificationType>))]
public enum NotificationType
{
    AccountUpdated, ServiceUpdated, RequestUpdated,
    NearFixBookingRequested, NearFixBookingAccepted, NearFixBookingRejected,
    NearFixBookingCancelled, NearFixBookingExpired, NearFixCancellationDeadlineReminder,
    NearFixStartRequested, NearFixStartApproved, NearFixStartRejected,
    NearFixStartReminder, NearFixStartExpired, NearFixWorkCompleted,
    NearFixCompletionConfirmed, NearFixServiceReminder,
    NearFixCompletionRejected, NearFixCompletionReviewDue, NearFixIssueReported,
    NearFixWorkResumed, NearFixAdminVerifiedCompletion, NearFixJobTerminated,
    NearFixPaymentRecorded, NearFixRatingAvailable, NearFixRatingPublished,
    NearFixComplaintSubmitted, NearFixComplaintUnderReview,
    NearFixComplaintResolved, NearFixComplaintRejected,
    NearFixBookingResponseReminder, NearFixBookingNoResponse, NearFixJobFollowUp,
    NearFixCancellationRequested, NearFixCancellationApproved, NearFixCancellationRejected
}

public sealed class NotificationQuery
{
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

// Trusted backend use only. Text is generated from reviewed templates, never user input.
public sealed record NotificationWriteRequest(Guid UserId, NotificationType NotificationType,
    Guid? ReferenceId = null, Guid? EventId = null);
public sealed record NotificationResponse(Guid NotificationId, NotificationModule Module, string Title,
    string Message, NotificationType NotificationType, Guid? ReferenceId, bool IsRead, DateTime? ReadAt, DateTime CreatedAt);
public sealed record NotificationPage(IReadOnlyList<NotificationResponse> Items, int Page, int PageSize, long TotalCount);
public sealed record NotificationUnreadCount(long Count);

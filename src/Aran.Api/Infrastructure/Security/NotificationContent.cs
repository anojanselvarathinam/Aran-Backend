using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;

namespace Aran.Api.Infrastructure.Security;

// No free text or substitutions: secret/key blacklists cannot reliably detect sensitive values.
// Add event templates only after reviewing their privacy and recipient requirements.
internal static class NotificationContent
{
    public static (NotificationModule Module, string Title, string Message) For(NotificationType type) => type switch
    {
        NotificationType.AccountUpdated => (NotificationModule.Shared, "Account update", "There is an update to your account. Open the application to review it."),
        NotificationType.ServiceUpdated => (NotificationModule.NearFix, "Service update", "There is an update to your service activity. Open the application to review it."),
        NotificationType.RequestUpdated => (NotificationModule.RescueLink, "Request update", "There is an update to your request activity. Open the application to review it."),
        NotificationType.NearFixBookingRequested => (NotificationModule.NearFix, "New booking", "A customer has requested your service."),
        NotificationType.NearFixBookingAccepted => (NotificationModule.NearFix, "Booking accepted", "Your service booking was accepted."),
        NotificationType.NearFixBookingRejected => (NotificationModule.NearFix, "Booking rejected", "Your service booking was rejected."),
        NotificationType.NearFixBookingCancelled => (NotificationModule.NearFix, "Booking cancelled", "A service booking was cancelled."),
        NotificationType.NearFixBookingExpired => (NotificationModule.NearFix, "Booking expired", "A pending service booking expired."),
        NotificationType.NearFixCancellationDeadlineReminder => (NotificationModule.NearFix, "Cancellation reminder", "Your booking cancellation deadline is approaching."),
        NotificationType.NearFixStartRequested => (NotificationModule.NearFix, "Start Work approval", "Your provider requested approval to start work."),
        NotificationType.NearFixStartApproved => (NotificationModule.NearFix, "Start Work approved", "The customer approved Start Work."),
        NotificationType.NearFixStartRejected => (NotificationModule.NearFix, "Start Work rejected", "The customer rejected the Start Work request."),
        NotificationType.NearFixStartReminder => (NotificationModule.NearFix, "Start Work reminder", "A Start Work request is awaiting your response."),
        NotificationType.NearFixStartExpired => (NotificationModule.NearFix, "Start Work expired", "The Start Work request expired."),
        NotificationType.NearFixWorkCompleted => (NotificationModule.NearFix, "Work completed", "Your provider marked the work complete. Please review it."),
        NotificationType.NearFixCompletionConfirmed => (NotificationModule.NearFix, "Completion confirmed", "The customer confirmed the completed work."),
        NotificationType.NearFixServiceReminder => (NotificationModule.NearFix, "Service reminder", "Your scheduled service time is approaching."),
        NotificationType.NearFixCompletionRejected => (NotificationModule.NearFix, "Completion disputed", "The customer rejected the completion submission. Admin review is required."),
        NotificationType.NearFixCompletionReviewDue => (NotificationModule.NearFix, "Completion review due", "The customer completion response window ended. Review the job."),
        NotificationType.NearFixIssueReported => (NotificationModule.NearFix, "Job issue reported", "The customer reported an issue with work in progress. Admin review is required."),
        NotificationType.NearFixWorkResumed => (NotificationModule.NearFix, "Work resumed", "An Admin approved continuation of the disputed job."),
        NotificationType.NearFixAdminVerifiedCompletion => (NotificationModule.NearFix, "Completion verified", "An Admin verified completion of the job."),
        NotificationType.NearFixJobTerminated => (NotificationModule.NearFix, "Job terminated", "An Admin terminated the incomplete job."),
        NotificationType.NearFixPaymentRecorded => (NotificationModule.NearFix, "Payment recorded", "A NearFix job payment was recorded. Open the application to review it."),
        NotificationType.NearFixRatingAvailable => (NotificationModule.NearFix, "Rating available", "Your completed NearFix job can now be rated."),
        NotificationType.NearFixRatingPublished => (NotificationModule.NearFix, "Rating published", "A rating for your NearFix job is now visible."),
        NotificationType.NearFixComplaintSubmitted => (NotificationModule.NearFix, "New complaint", "A NearFix complaint was submitted for Admin review."),
        NotificationType.NearFixComplaintUnderReview => (NotificationModule.NearFix, "Complaint under review", "An Admin started reviewing your NearFix complaint."),
        NotificationType.NearFixComplaintResolved => (NotificationModule.NearFix, "Complaint resolved", "Your NearFix complaint has a resolution. Open the application to review it."),
        NotificationType.NearFixComplaintRejected => (NotificationModule.NearFix, "Complaint rejected", "Your NearFix complaint has a decision. Open the application to review it."),
        NotificationType.NearFixBookingResponseReminder => (NotificationModule.NearFix, "Booking awaiting reply", "A customer booking request is still waiting for your response."),
        NotificationType.NearFixBookingNoResponse => (NotificationModule.NearFix, "No reply from provider", "Your provider has not replied yet. Open the booking to resend the request or close it."),
        NotificationType.NearFixJobFollowUp => (NotificationModule.NearFix, "Job follow-up", "Work started eight hours ago. If the job is still continuing no action is needed; otherwise report a problem from the job."),
        NotificationType.NearFixCancellationRequested => (NotificationModule.NearFix, "Cancellation request", "A cancellation request for a NearFix booking is waiting for Admin review."),
        NotificationType.NearFixCancellationApproved => (NotificationModule.NearFix, "Cancellation approved", "An Admin approved the cancellation request. The booking is cancelled."),
        NotificationType.NearFixCancellationRejected => (NotificationModule.NearFix, "Cancellation rejected", "An Admin rejected the cancellation request. The booking stays active."),
        _ => throw new ValidationException("Notification type is not supported.")
    };
}

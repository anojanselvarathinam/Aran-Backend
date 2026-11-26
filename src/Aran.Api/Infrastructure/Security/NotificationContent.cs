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
        _ => throw new ValidationException("Notification type is not supported.")
    };
}

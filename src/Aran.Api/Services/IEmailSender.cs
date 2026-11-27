namespace Aran.Api.Services;

public interface IEmailSender
{
    Task SendEmailAsync(
        string recipientEmail,
        string subject,
        string messageBody,
        CancellationToken cancellationToken);
}

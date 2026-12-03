using Aran.Api.Configuration;
using Aran.Api.Services;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Aran.Api.Infrastructure;

public sealed class GmailEmailSender : IEmailSender
{
    private readonly SmtpOptions _options;
    private readonly ILogger<GmailEmailSender> _logger;

    public GmailEmailSender(
        IOptions<SmtpOptions> options,
        ILogger<GmailEmailSender> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task SendEmailAsync(
        string recipientEmail,
        string subject,
        string messageBody,
        CancellationToken cancellationToken)
    {
        ValidateConfiguration();
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientEmail);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(messageBody);

        var from = MailboxAddress.Parse(_options.Username);
        var recipient = MailboxAddress.Parse(recipientEmail);
        var message = new MimeMessage();
        message.From.Add(from);
        message.To.Add(recipient);
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = messageBody };

        using var client = new SmtpClient();
        var isConnected = false;

        try
        {
            await client.ConnectAsync(
                _options.Host,
                _options.Port,
                SecureSocketOptions.StartTls,
                cancellationToken);
            isConnected = true;

            await client.AuthenticateAsync(
                _options.Username,
                _options.Password,
                cancellationToken);

            await client.SendAsync(new SmtpSendRequest(message), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Email delivery failed. SMTP error type: {ErrorType}",
                exception.GetType().Name);
            throw new InvalidOperationException("Email delivery failed.");
        }
        finally
        {
            if (isConnected)
            {
                try
                {
                    await client.DisconnectAsync(true, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    _logger.LogDebug(
                        "SMTP disconnect failed. SMTP error type: {ErrorType}",
                        exception.GetType().Name);
                }
            }
        }
    }

    private void ValidateConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_options.Host) ||
            _options.Port != SmtpOptions.DefaultPort ||
            string.IsNullOrWhiteSpace(_options.Username) ||
            string.IsNullOrWhiteSpace(_options.Password) ||
            !MailboxAddress.TryParse(_options.Username, out _))
        {
            throw new InvalidOperationException(
                "SMTP configuration is missing or invalid. Configure Smtp:Host, Smtp:Port (587), Smtp:Username, and Smtp:Password.");
        }
    }
}

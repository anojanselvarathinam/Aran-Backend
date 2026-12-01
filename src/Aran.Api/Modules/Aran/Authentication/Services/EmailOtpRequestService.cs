using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Aran.Api.Services;

public sealed class EmailOtpRequestService : IEmailOtpRequestService
{
    private const string EmailSubject = "Your Aran login code";

    private readonly AranDbContext _dbContext;
    private readonly IEmailOtpService _otpService;
    private readonly IEmailSender _emailSender;
    private readonly ILogger<EmailOtpRequestService> _logger;

    public EmailOtpRequestService(
        AranDbContext dbContext,
        IEmailOtpService otpService,
        IEmailSender emailSender,
        ILogger<EmailOtpRequestService> logger)
    {
        _dbContext = dbContext;
        _otpService = otpService;
        _emailSender = emailSender;
        _logger = logger;
    }

    public async Task RequestOtpAsync(
        string? email,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = NormalizeEmail(email);
        if (normalizedEmail is null)
        {
            return;
        }

        PendingOtpDelivery? pendingDelivery = null;
        var failureStage = "transaction start";
        try
        {
            pendingDelivery = await ReserveChallengeAsync(
                normalizedEmail,
                stage => failureStage = stage,
                cancellationToken);
            if (pendingDelivery is null)
            {
                return;
            }

            failureStage = "SMTP sending";
            var body = $"Your Aran login code is {pendingDelivery.OtpCode}. It expires in five minutes.";
            await _emailSender.SendEmailAsync(
                pendingDelivery.RecipientEmail,
                EmailSubject,
                body,
                cancellationToken);

            // The conditional update avoids marking a newer challenge sent if
            // this delivery completes after a later permitted resend.
            failureStage = "sent_at update";
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.email_otp_challenges
                SET sent_at = {DateTimeOffset.UtcNow}
                WHERE user_id = {pendingDelivery.UserId}
                  AND otp_hash = {pendingDelivery.OtpHash}
                  AND sent_at IS NULL
                """, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Email OTP request failed at stage {FailureStage}. Exception type: {ExceptionType}. PostgreSQL SQLSTATE: {SqlState}.",
                failureStage,
                exception.GetType().Name,
                FindPostgresSqlState(exception));
        }
        finally
        {
            if (pendingDelivery is not null)
            {
                CryptographicOperations.ZeroMemory(pendingDelivery.OtpHash);
            }
        }
    }

    private async Task<PendingOtpDelivery?> ReserveChallengeAsync(
        string normalizedEmail,
        Action<string> setFailureStage,
        CancellationToken cancellationToken)
    {
        setFailureStage("transaction start");
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(cancellationToken);

        var connection = _dbContext.Database.GetDbConnection();
        Guid? lockedUserId = null;
        string? recipientEmail = null;
        setFailureStage("user row lock");
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """
                SELECT user_id, login_identifier
                FROM public.users
                WHERE normalized_login_identifier = @normalized_email
                  AND account_status = 'active'
                  AND EXISTS (
                      SELECT 1
                      FROM public.user_roles
                      WHERE user_roles.user_id = users.user_id
                  )
                FOR UPDATE
                """;

            var emailParameter = new NpgsqlParameter("normalized_email", normalizedEmail);
            command.Parameters.Add(emailParameter);

            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    lockedUserId = reader.GetGuid(0);
                    recipientEmail = reader.GetString(1);
                }
            }
        }

        // Close both the reader and its command before committing or issuing
        // another operation on the same Npgsql connection.
        if (lockedUserId is not Guid userId || recipientEmail is null)
        {
            setFailureStage("transaction commit");
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        // Do not deliver to a stale or malformed login identifier if the
        // denormalized login fields do not agree with the request.
        if (!string.Equals(
                NormalizeEmail(recipientEmail),
                normalizedEmail,
                StringComparison.Ordinal))
        {
            setFailureStage("transaction commit");
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        setFailureStage("challenge lookup");
        var challenge = await _dbContext.EmailOtpChallenges
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        if (challenge is not null)
        {
            var cooldownAnchor = challenge.SentAt is DateTimeOffset sentAt && sentAt > challenge.CreatedAt
                ? sentAt
                : challenge.CreatedAt;

            if (now < cooldownAnchor.Add(_otpService.ResendCooldown))
            {
                setFailureStage("transaction commit");
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
        }

        setFailureStage("OTP generation");
        var generated = _otpService.Generate(userId);
        var hashTransferredToDelivery = false;
        try
        {
            if (challenge is null)
            {
                challenge = new EmailOtpChallenge
                {
                    UserId = userId,
                    OtpHash = generated.OtpHash,
                    CreatedAt = now,
                    SentAt = null,
                    ExpiresAt = generated.ExpiresAtUtc,
                    FailedAttempts = 0,
                    ConsumedAt = null
                };
                _dbContext.EmailOtpChallenges.Add(challenge);
            }
            else
            {
                // Persist the request time as the reservation anchor. This enforces
                // cooldown even while SMTP delivery is in progress or has failed.
                challenge.OtpHash = generated.OtpHash;
                challenge.CreatedAt = now;
                challenge.SentAt = null;
                challenge.ExpiresAt = generated.ExpiresAtUtc;
                challenge.FailedAttempts = 0;
                challenge.ConsumedAt = null;
            }

            setFailureStage("challenge save");
            await _dbContext.SaveChangesAsync(cancellationToken);
            setFailureStage("transaction commit");
            await transaction.CommitAsync(cancellationToken);

            hashTransferredToDelivery = true;
            return new PendingOtpDelivery(
                userId,
                recipientEmail,
                generated.OtpCode,
                generated.OtpHash);
        }
        finally
        {
            if (!hashTransferredToDelivery)
            {
                CryptographicOperations.ZeroMemory(generated.OtpHash);
            }
        }
    }

    private static string? FindPostgresSqlState(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is PostgresException postgresException)
            {
                return postgresException.SqlState;
            }

            if (current is AggregateException aggregateException)
            {
                foreach (var innerException in aggregateException.InnerExceptions)
                {
                    pending.Push(innerException);
                }
            }

            if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }

        return null;
    }

    private static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (normalizedEmail.Length > 254 ||
            !new EmailAddressAttribute().IsValid(normalizedEmail))
        {
            return null;
        }

        return normalizedEmail;
    }

    private sealed record PendingOtpDelivery(
        Guid UserId,
        string RecipientEmail,
        string OtpCode,
        byte[] OtpHash);
}

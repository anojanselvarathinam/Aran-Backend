using System.ComponentModel.DataAnnotations;
using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Aran.Api.Services;

public sealed class EmailOtpVerificationService : IEmailOtpVerificationService
{
    private readonly AranDbContext _db;
    private readonly IEmailOtpService _otpService;

    public EmailOtpVerificationService(AranDbContext db, IEmailOtpService otpService)
    {
        _db = db;
        _otpService = otpService;
    }

    public async Task<LoginResult> VerifyAsync(string? email, string? otp, CancellationToken cancellationToken)
    {
        var normalizedEmail = NormalizeEmail(email);
        if (normalizedEmail is null || !IsSixAsciiDigits(otp)) return LoginResult.Failed();

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var connection = _db.Database.GetDbConnection();
        Guid? userId = null;
        string? storedEmail = null;
        string? status = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = "SELECT user_id, login_identifier, account_status FROM public.users WHERE normalized_login_identifier = @email FOR UPDATE";
            command.Parameters.Add(new NpgsqlParameter("email", normalizedEmail));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                userId = reader.GetGuid(0);
                storedEmail = reader.GetString(1);
                status = reader.GetString(2);
            }
        }

        if (userId is not Guid id || status != "active" || NormalizeEmail(storedEmail) != normalizedEmail)
        {
            await transaction.CommitAsync(cancellationToken);
            return LoginResult.Failed();
        }

        var challenge = await _db.EmailOtpChallenges.SingleOrDefaultAsync(x => x.UserId == id, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (challenge is null || challenge.SentAt is null || challenge.ConsumedAt is not null ||
            challenge.ExpiresAt <= now || challenge.FailedAttempts >= _otpService.MaximumFailedAttempts)
        {
            await transaction.CommitAsync(cancellationToken);
            return LoginResult.Failed();
        }

        if (!_otpService.Verify(id, otp!, challenge.OtpHash))
        {
            challenge.FailedAttempts = Math.Min(challenge.FailedAttempts + 1, _otpService.MaximumFailedAttempts);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return LoginResult.Failed();
        }

        // Check live account roles and update last login while user and challenge remain locked.
        var roles = await _db.UserRoles.AsNoTracking().Where(x => x.UserId == id)
            .Select(x => new LoginRole(x.Role.RoleCode, x.Role.Scope)).ToArrayAsync(cancellationToken);
        var allowed = roles.Where(role => role.RoleCode switch
        {
            "admin" => role.Scope == "shared",
            "normal_user" => role.Scope == "shared",
            "service_provider" => role.Scope == "nearfix",
            "donor" or "volunteer" => role.Scope == "rescuelink",
            _ => false
        }).ToArray();
        if (allowed.Length == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return LoginResult.Failed();
        }

        challenge.ConsumedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = "UPDATE public.users SET last_login_at = @now, updated_at = @now WHERE user_id = @user_id AND account_status = 'active'";
            command.Parameters.Add(new NpgsqlParameter("now", now));
            command.Parameters.Add(new NpgsqlParameter("user_id", id));
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return LoginResult.Failed();
            }
        }
        var version = await _db.UserCredentials.Where(x => x.UserId == id).Select(x => x.PasswordChangedAt).SingleOrDefaultAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return LoginResult.Succeeded(id, allowed, version);
    }

    private static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var normalized = email.Trim().ToLowerInvariant();
        return normalized.Length <= 254 && new EmailAddressAttribute().IsValid(normalized) ? normalized : null;
    }

    private static bool IsSixAsciiDigits(string? otp) => otp is { Length: 6 } && otp.All(c => c is >= '0' and <= '9');
}

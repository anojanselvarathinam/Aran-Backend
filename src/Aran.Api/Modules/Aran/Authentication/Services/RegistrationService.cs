
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Aran.Api.Configuration;

namespace Aran.Api.Services;

public sealed class RegistrationService : IRegistrationService
{
    private static readonly IReadOnlyDictionary<string, string> PublicRoles =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["normal_user"] = "pending",
            ["service_provider"] = "pending"
        };

    // Actual Supabase PostgreSQL unique constraint name
    private const string NormalizedLoginUniqueConstraint =
        "users_normalized_login_identifier_key";

    private readonly AranDbContext _dbContext;
    private readonly PasswordHashingService _passwordHashingService;
    private readonly IEmailOtpService _otpService;
    private readonly IEmailSender _emailSender;
    private readonly ILogger<RegistrationService> _logger;

    public RegistrationService(
        AranDbContext dbContext,
        PasswordHashingService passwordHashingService,
        IEmailOtpService otpService,
        IEmailSender emailSender,
        ILogger<RegistrationService> logger)
    {
        _dbContext = dbContext;
        _passwordHashingService = passwordHashingService;
        _otpService = otpService;
        _emailSender = emailSender;
        _logger = logger;
    }

    public async Task<RegistrationResult> RegisterAsync(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (!PublicRoles.TryGetValue(request.Role, out var accountStatus))
        {
            return new RegistrationResult(
                RegistrationResultKind.InvalidRole);
        }

        var mobile = NormalizeMobile(request.MobileNumber);
        if (mobile is null || !request.AcceptTerms || !request.AcceptPrivacy)
            return new RegistrationResult(RegistrationResultKind.InvalidInput);

        // A provider registration carries all four professional details. Partial details are
        // refused, so a provider is never silently registered as a customer without the
        // pending application the Admin panel reviews.
        var providerDetails = ReadProviderDetails(request);
        if (providerDetails == ProviderDetails.Incomplete)
            return new RegistrationResult(RegistrationResultKind.IncompleteProviderDetails);
        Guid? providerRoleId = null;
        if (providerDetails == ProviderDetails.Complete)
        {
            providerRoleId = await _dbContext.Roles.AsNoTracking()
                .Where(x => x.RoleCode == "service_provider" && x.Scope == "nearfix")
                .Select(x => (Guid?)x.RoleId)
                .SingleOrDefaultAsync(cancellationToken);
            if (providerRoleId is null)
                return new RegistrationResult(RegistrationResultKind.RoleUnavailable);
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var existing = await _dbContext.Users
            .Include(user => user.Credential)
            .Include(user => user.Profile)
            .SingleOrDefaultAsync(
                user => user.NormalizedLoginIdentifier == normalizedEmail,
                cancellationToken);

        if (existing is not null)
        {
            // An earlier attempt created the account but its email code was
            // never verified. Let the same person (same password) continue:
            // refresh their details and send a new code instead of a conflict.
            if (existing.AccountStatus == "pending" &&
                existing.Credential is not null &&
                _passwordHashingService.VerifyPassword(request.Password, existing.Credential.PasswordHash))
            {
                if (existing.Profile is not null)
                {
                    existing.Profile.DisplayName = request.DisplayName;
                    existing.Profile.MobileNumber = mobile;
                    existing.Profile.TermsAcceptedAtUtc = DateTimeOffset.UtcNow;
                    existing.Profile.PrivacyAcceptedAtUtc = DateTimeOffset.UtcNow;
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                await AddProviderApplicationAsync(existing.UserId, providerRoleId, request, cancellationToken);

                try { await ResendOtpAsync(request.Email, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception) { _logger.LogWarning("Registration OTP delivery failed; resend remains available."); }

                return new RegistrationResult(
                    RegistrationResultKind.Created,
                    new RegisterResponse(existing.UserId, request.Role, existing.AccountStatus, true));
            }

            return new RegistrationResult(
                RegistrationResultKind.Conflict);
        }

        var assignedRoleCode = request.Role == "service_provider" ? "normal_user" : request.Role;
        var role = await _dbContext.Roles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                existingRole => existingRole.RoleCode == assignedRoleCode &&
                    (assignedRoleCode != "normal_user" || existingRole.Scope == "shared"),
                cancellationToken);

        if (role is null)
        {
            return new RegistrationResult(
                RegistrationResultKind.RoleUnavailable);
        }

        var passwordHash =
            _passwordHashingService.HashPassword(request.Password);

        await using var transaction =
            await _dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        var user = new User
        {
            LoginIdentifier = request.Email,
            NormalizedLoginIdentifier = normalizedEmail,
            AccountStatus = accountStatus
        };

        user.Credential = new UserCredential
        {
            User = user,
            PasswordHash = passwordHash,
            PasswordChangedAt = DateTimeOffset.UtcNow
        };

        user.Profile = new UserProfile
        {
            User = user,
            DisplayName = request.DisplayName,
            MobileNumber = mobile,
            TermsAcceptedAtUtc = DateTimeOffset.UtcNow,
            PrivacyAcceptedAtUtc = DateTimeOffset.UtcNow
        };

        user.UserRoles.Add(new UserRole
        {
            User = user,
            RoleId = role.RoleId
        });

        _dbContext.Users.Add(user);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            await AddProviderApplicationAsync(user.UserId, providerRoleId, request, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (IsNormalizedIdentifierConflict(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            return new RegistrationResult(
                RegistrationResultKind.Conflict);
        }

        try { await ResendOtpAsync(request.Email, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { _logger.LogWarning("Registration OTP delivery failed; resend remains available."); }

        return new RegistrationResult(
            RegistrationResultKind.Created,
            new RegisterResponse(
                user.UserId,
                request.Role,
                accountStatus,
                true));
    }

    private enum ProviderDetails { None, Complete, Incomplete }

    // The mobile app registers providers with the base "normal_user" role (provider
    // access only comes from Admin approval), so the provider details themselves
    // mark a provider registration.
    private static ProviderDetails ReadProviderDetails(RegisterRequest request)
    {
        bool[] supplied =
        [
            !string.IsNullOrWhiteSpace(request.ProviderSpecialization),
            request.ProviderExperienceYears is not null,
            !string.IsNullOrWhiteSpace(request.ProviderServiceArea),
            !string.IsNullOrWhiteSpace(request.ProviderDescription)
        ];
        if (supplied.All(x => x)) return ProviderDetails.Complete;
        return supplied.Any(x => x) ? ProviderDetails.Incomplete : ProviderDetails.None;
    }

    /// <summary>
    /// Creates the pending NearFix provider application for a provider
    /// registration that carries its professional details, unless one is
    /// already pending. Approval still requires a verified (active) account.
    /// </summary>
    private async Task AddProviderApplicationAsync(Guid userId, Guid? providerRoleId, RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (providerRoleId is not { } roleId) return;

        if (await _dbContext.RoleApplications.AnyAsync(x => x.UserId == userId &&
                x.RoleId == roleId && x.Status == RoleApplicationStatus.Pending,
                cancellationToken))
            return;

        var description = request.ProviderDescription!.Trim();
        var now = DateTime.UtcNow;
        _dbContext.RoleApplications.Add(new RoleApplication
        {
            ApplicationId = Guid.NewGuid(),
            UserId = userId,
            RoleId = roleId,
            Reason = description.Length > 1000 ? description[..1000] : description,
            Specialization = request.ProviderSpecialization!.Trim(),
            ExperienceYears = request.ProviderExperienceYears,
            ServiceArea = request.ProviderServiceArea!.Trim(),
            ProfessionalDescription = description,
            Status = RoleApplicationStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        });
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ResendOtpAsync(string email, CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        GeneratedEmailOtp? generated = null;
        Guid userId;
        string recipient;
        await using (var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            var user = await _dbContext.Users.SingleOrDefaultAsync(x => x.NormalizedLoginIdentifier == normalizedEmail, cancellationToken);
            if (user is null || user.AccountStatus != "pending") return;
            await LockUserAsync(user.UserId, transaction, cancellationToken);
            var challenge = await _dbContext.RegistrationOtpChallenges.SingleOrDefaultAsync(x => x.UserId == user.UserId, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            if (challenge?.ConsumedAt is not null ||
                challenge is not null && !OtpRetryPolicy.CanResend(now, challenge.CreatedAt,
                    challenge.SentAt, _otpService.ResendCooldown)) return;
            generated = _otpService.GenerateRegistration(user.UserId);
            if (challenge is null)
            {
                challenge = new RegistrationOtpChallenge { UserId = user.UserId, OtpHash = generated.OtpHash.ToArray(),
                    CreatedAt = now, ExpiresAt = generated.ExpiresAtUtc };
                _dbContext.RegistrationOtpChallenges.Add(challenge);
            }
            else
            {
                challenge.OtpHash = generated.OtpHash.ToArray();
                challenge.CreatedAt = now;
                challenge.ExpiresAt = generated.ExpiresAtUtc;
                challenge.SentAt = null;
            }
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            userId = user.UserId;
            recipient = user.LoginIdentifier;
        }
        try
        {
            await _emailSender.SendEmailAsync(recipient, "Your Aran registration code",
                $"Your Aran registration code is {generated!.OtpCode}. It expires in five minutes.", cancellationToken);
            await _dbContext.RegistrationOtpChallenges.Where(x => x.UserId == userId && x.OtpHash == generated.OtpHash && x.SentAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SentAt, DateTimeOffset.UtcNow)
                    .SetProperty(x => x.FailedAttempts, 0), cancellationToken);
        }
        finally { CryptographicOperations.ZeroMemory(generated!.OtpHash); }
    }

    public async Task<bool> VerifyOtpAsync(string email, string otp, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(otp ?? "", "^[0-9]{6}$")) return false;
        var normalizedEmail = email.Trim().ToLowerInvariant();
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var user = await _dbContext.Users.SingleOrDefaultAsync(x => x.NormalizedLoginIdentifier == normalizedEmail, cancellationToken);
        if (user is null || user.AccountStatus != "pending") return false;
        await LockUserAsync(user.UserId, transaction, cancellationToken);
        var challenge = await _dbContext.RegistrationOtpChallenges.SingleOrDefaultAsync(x => x.UserId == user.UserId, cancellationToken);
        if (challenge is null || challenge.SentAt is null || challenge.ConsumedAt is not null ||
            challenge.ExpiresAt <= DateTimeOffset.UtcNow || challenge.FailedAttempts >= _otpService.MaximumFailedAttempts) return false;
        if (!_otpService.VerifyRegistration(user.UserId, otp!, challenge.OtpHash))
        {
            challenge.FailedAttempts++;
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }
        challenge.ConsumedAt = DateTimeOffset.UtcNow;
        var roleCodes = await _dbContext.UserRoles.Where(x => x.UserId == user.UserId)
            .Select(x => x.Role.RoleCode).ToArrayAsync(cancellationToken);
        if (roleCodes.Contains("normal_user") || roleCodes.Contains("donor") || roleCodes.Contains("service_provider"))
            user.AccountStatus = "active";
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public static string? NormalizeMobile(string? value)
    {
        if (value is null) return null;
        var input = value.Trim().Replace(" ", "").Replace("-", "");
        if (input.StartsWith("0", StringComparison.Ordinal) && input.Length == 10) input = "+94" + input[1..];
        else if (input.StartsWith("94", StringComparison.Ordinal) && input.Length == 11) input = "+" + input;
        return Regex.IsMatch(input, "^\\+947[0-9]{8}$") ? input : null;
    }

    private async Task LockUserAsync(Guid userId, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        if (!_dbContext.Database.IsNpgsql()) return;
        var connection = _dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT user_id FROM public.users WHERE user_id = @id FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("id", userId));
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static bool IsNormalizedIdentifierConflict(
        DbUpdateException exception)
    {
        return exception.GetBaseException() is PostgresException postgresException &&
               postgresException.SqlState == PostgresErrorCodes.UniqueViolation &&
               postgresException.ConstraintName == NormalizedLoginUniqueConstraint;
    }
}

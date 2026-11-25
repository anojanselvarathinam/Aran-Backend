
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Services;

public sealed class RegistrationService : IRegistrationService
{
    private static readonly IReadOnlyDictionary<string, string> PublicRoles =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["normal_user"] = "active",
            ["service_provider"] = "pending",
            ["donor"] = "active",
            ["volunteer"] = "pending"
        };

    // Actual Supabase PostgreSQL unique constraint name
    private const string NormalizedLoginUniqueConstraint =
        "users_normalized_login_identifier_key";

    private readonly AranDbContext _dbContext;
    private readonly PasswordHashingService _passwordHashingService;

    public RegistrationService(
        AranDbContext dbContext,
        PasswordHashingService passwordHashingService)
    {
        _dbContext = dbContext;
        _passwordHashingService = passwordHashingService;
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

        var normalizedEmail = request.Email.ToLowerInvariant();

        var alreadyRegistered = await _dbContext.Users
            .AsNoTracking()
            .AnyAsync(
                user => user.NormalizedLoginIdentifier == normalizedEmail,
                cancellationToken);

        if (alreadyRegistered)
        {
            return new RegistrationResult(
                RegistrationResultKind.Conflict);
        }

        var role = await _dbContext.Roles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                existingRole => existingRole.RoleCode == request.Role,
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
            DisplayName = request.DisplayName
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

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (IsNormalizedIdentifierConflict(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            return new RegistrationResult(
                RegistrationResultKind.Conflict);
        }

        return new RegistrationResult(
            RegistrationResultKind.Created,
            new RegisterResponse(
                user.UserId,
                request.Role,
                accountStatus,
                accountStatus == "pending"));
    }

    private static bool IsNormalizedIdentifierConflict(
        DbUpdateException exception)
    {
        return exception.GetBaseException() is PostgresException postgresException &&
               postgresException.SqlState == PostgresErrorCodes.UniqueViolation &&
               postgresException.ConstraintName == NormalizedLoginUniqueConstraint;
    }
}

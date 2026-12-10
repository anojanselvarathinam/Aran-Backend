using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public enum AdminProvisioningResult
{
    Created,
    DuplicateEmail,
    DuplicateUsername,
    MaximumReached,
    ExistingDataConflict,
    AdminRoleUnavailable
}

/// <summary>One-time trusted terminal provisioning. Public registration never calls this service.</summary>
public sealed class AdminProvisioningService(AranDbContext db, PasswordHashingService passwords,
    IAuditLogWriter audit, TimeProvider clock)
{
    public const string MaximumReachedMessage = "Maximum Admin account limit reached. Only two Admin accounts are permitted.";
    public const int MaximumAdminAccounts = 2;

    public static void ValidatePasswordConfirmation(string password, string confirmation)
    {
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            throw new ValidationException("Password confirmation did not match.");
    }

    public static string ValidateUsername(string username)
    {
        var value = username?.Trim() ?? string.Empty;
        if (value.Length is < 3 or > 32 || value.Any(c => !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '.' or '_' or '-')))
            throw new ValidationException("Username must be 3 to 32 letters, numbers, dots, underscores or hyphens.");
        return value;
    }

    public async Task<AdminProvisioningResult> CreateAsync(string displayName, string username, string email,
        string password, CancellationToken cancellationToken = default)
    {
        var request = new RegisterRequest { DisplayName = displayName, Email = email,
            Password = password, Role = "admin" };
        Validator.ValidateObject(request, new ValidationContext(request), validateAllProperties: true);
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var validUsername = ValidateUsername(username);
        var normalizedUsername = validUsername.ToLowerInvariant();
        if (await db.Users.AnyAsync(x => x.NormalizedLoginIdentifier == normalizedEmail, cancellationToken))
            return AdminProvisioningResult.DuplicateEmail;
        if (await db.Users.AnyAsync(x => x.NormalizedUsername == normalizedUsername, cancellationToken))
            return AdminProvisioningResult.DuplicateUsername;

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var adminRole = db.Database.IsNpgsql()
            ? await db.Roles.FromSqlInterpolated($"SELECT * FROM public.roles WHERE role_code = {"admin"} AND scope = {"shared"} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : await db.Roles.SingleOrDefaultAsync(x => x.RoleCode == "admin" && x.Scope == "shared", cancellationToken);
        if (adminRole is null) return AdminProvisioningResult.AdminRoleUnavailable;

        // The role row is the serialization point for setup commands. The database trigger
        // applies the same lock for every application-level assignment path.
        var count = await db.UserRoles.CountAsync(x => x.RoleId == adminRole.RoleId, cancellationToken);
        if (count > MaximumAdminAccounts) return AdminProvisioningResult.ExistingDataConflict;
        if (count >= MaximumAdminAccounts) return AdminProvisioningResult.MaximumReached;
        if (await db.Users.AnyAsync(x => x.NormalizedLoginIdentifier == normalizedEmail, cancellationToken))
            return AdminProvisioningResult.DuplicateEmail;
        if (await db.Users.AnyAsync(x => x.NormalizedUsername == normalizedUsername, cancellationToken))
            return AdminProvisioningResult.DuplicateUsername;

        var now = clock.GetUtcNow();
        var user = new User
        {
            UserId = Guid.NewGuid(), LoginIdentifier = request.Email.Trim(),
            NormalizedLoginIdentifier = normalizedEmail, AccountStatus = "active",
            Username = validUsername, NormalizedUsername = normalizedUsername,
            CreatedAt = now, UpdatedAt = now
        };
        user.Credential = new UserCredential
        {
            User = user, PasswordHash = passwords.HashPassword(request.Password), PasswordChangedAt = now,
            CreatedAt = now
        };
        user.Profile = new UserProfile
        {
            User = user, DisplayName = request.DisplayName, CreatedAt = now, UpdatedAt = now
        };
        user.UserRoles.Add(new UserRole { User = user, Role = adminRole, RoleId = adminRole.RoleId, AssignedAt = now });
        db.Users.Add(user);
        audit.Stage(new(null, AuditModule.Shared, AuditAction.Created, AuditEntityType.User,
            user.UserId, NewValues: JsonSerializer.SerializeToElement(new { roleCode = "admin", scope = "shared" })),
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AdminProvisioningResult.Created;
    }
}

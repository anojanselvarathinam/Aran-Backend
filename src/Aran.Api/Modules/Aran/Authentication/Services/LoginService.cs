using System.Security.Cryptography;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class LoginService : ILoginService
{
    private static readonly Lazy<string> DummyPasswordHash =
        new(CreateDummyPasswordHash, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly AranDbContext _dbContext;
    private readonly PasswordHashingService _passwordHashingService;

    public LoginService(
        AranDbContext dbContext,
        PasswordHashingService passwordHashingService)
    {
        _dbContext = dbContext;
        _passwordHashingService = passwordHashingService;
    }

    public async Task<LoginResult> LoginAsync(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        var adminPath = !string.IsNullOrWhiteSpace(request.Identifier);
        if (adminPath && !string.IsNullOrWhiteSpace(request.Email) &&
            !string.Equals(request.Email.Trim(), request.Identifier!.Trim(), StringComparison.OrdinalIgnoreCase))
            return LoginResult.Failed();
        var identifier = (adminPath ? request.Identifier! : request.Email).Trim().ToLowerInvariant();
        var isEmail = identifier.Contains('@');

        var user = await _dbContext.Users
            .AsNoTracking()
            .Include(existingUser => existingUser.Credential)
            .Include(existingUser => existingUser.UserRoles)
                .ThenInclude(userRole => userRole.Role)
            .SingleOrDefaultAsync(
                existingUser => isEmail ? existingUser.NormalizedLoginIdentifier == identifier :
                    adminPath && existingUser.NormalizedUsername == identifier,
                cancellationToken);

        var passwordHash = user?.Credential?.PasswordHash;
        var passwordIsValid = passwordHash is null
            ? _passwordHashingService.VerifyPassword(request.Password, DummyPasswordHash.Value)
            : _passwordHashingService.VerifyPassword(request.Password, passwordHash);

        if (user is null ||
            passwordHash is null ||
            !passwordIsValid ||
            !string.Equals(user.AccountStatus, "active", StringComparison.Ordinal))
        {
            return LoginResult.Failed();
        }

        var roles = user.UserRoles
            .Where(userRole => userRole.Role is not null)
            .Select(userRole => new LoginRole(
                userRole.Role.RoleCode,
                userRole.Role.Scope))
            .ToArray();

        var hasPendingProviderApplication = await _dbContext.RoleApplications
            .AsNoTracking()
            .AnyAsync(application =>
                application.UserId == user.UserId &&
                application.Role.RoleCode == "service_provider" &&
                application.Status == RoleApplicationStatus.Pending,
                cancellationToken);
        if (hasPendingProviderApplication)
        {
            return LoginResult.Failed();
        }

        if (roles.Length == 0 || (adminPath && !roles.Any(role => role.RoleCode == "admin" && role.Scope == "shared")))
        {
            return LoginResult.Failed();
        }

        return LoginResult.Succeeded(user.UserId, roles, user.Credential!.PasswordChangedAt);
    }

    private static string CreateDummyPasswordHash()
    {
        var randomPasswordBytes = RandomNumberGenerator.GetBytes(32);

        try
        {
            var randomPassword = Convert.ToBase64String(randomPasswordBytes);
            return new PasswordHashingService().HashPassword(randomPassword);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(randomPasswordBytes);
        }
    }
}

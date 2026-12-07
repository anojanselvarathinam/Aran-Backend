using System.Security.Cryptography;
using Aran.Api.Controllers;
using Aran.Api.DTOs.Authentication;
using Aran.Api.Infrastructure.Persistence;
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
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var user = await _dbContext.Users
            .AsNoTracking()
            .Include(existingUser => existingUser.Credential)
            .Include(existingUser => existingUser.UserRoles)
                .ThenInclude(userRole => userRole.Role)
            .SingleOrDefaultAsync(
                existingUser => existingUser.NormalizedLoginIdentifier == normalizedEmail,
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

        if (roles.Length == 0)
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

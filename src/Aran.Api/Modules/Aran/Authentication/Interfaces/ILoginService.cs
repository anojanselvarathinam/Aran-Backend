using Aran.Api.DTOs.Authentication;

namespace Aran.Api.Controllers;

public interface ILoginService
{
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken);
}

public enum LoginResultKind
{
    Authenticated,
    AuthenticationFailed
}

public sealed record LoginRole(string RoleCode, string Scope);

public sealed record LoginResult(
    LoginResultKind Kind,
    Guid? UserId = null,
    IReadOnlyList<LoginRole>? Roles = null,
    DateTimeOffset? CredentialVersion = null)
{
    public static LoginResult Failed() =>
        new(LoginResultKind.AuthenticationFailed);

    public static LoginResult Succeeded(Guid userId, IReadOnlyList<LoginRole> roles, DateTimeOffset? credentialVersion = null) =>
        new(LoginResultKind.Authenticated, userId, roles, credentialVersion);
}

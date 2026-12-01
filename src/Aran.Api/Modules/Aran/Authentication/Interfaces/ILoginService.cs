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
    IReadOnlyList<LoginRole>? Roles = null)
{
    public static LoginResult Failed() =>
        new(LoginResultKind.AuthenticationFailed);

    public static LoginResult Succeeded(Guid userId, IReadOnlyList<LoginRole> roles) =>
        new(LoginResultKind.Authenticated, userId, roles);
}

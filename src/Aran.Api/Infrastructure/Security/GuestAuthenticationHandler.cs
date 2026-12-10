using System.Security.Claims;
using System.Text.Encodings.Web;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aran.Api.Infrastructure.Security;

public sealed class GuestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, GuestService guests)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Guest";
    public static string ReadToken(HttpRequest request)
    {
        var value = request.Headers.Authorization.ToString();
        return value.StartsWith("Guest ", StringComparison.OrdinalIgnoreCase) ? value[6..] : "";
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ReadToken(Request);
        if (token.Length == 0) return AuthenticateResult.NoResult();
        try
        {
            var guest = await guests.RestoreAsync(token, Context.RequestAborted);
            // Deliberately no registered subject, role or scope claims.
            var identity = new ClaimsIdentity([new Claim("guest_id", guest.GuestId.ToString())], SchemeName);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
        }
        catch (GuestRequestException) { return AuthenticateResult.Fail("Invalid guest session."); }
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = SchemeName;
        return Response.WriteAsJsonAsync(new ProblemDetails { Status = 401, Title = "A valid guest session is required." }, Context.RequestAborted);
    }
}

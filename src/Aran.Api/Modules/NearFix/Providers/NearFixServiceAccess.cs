using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

// Local eligibility checks supplement existing JWT policies without changing Authentication.
public sealed class NearFixServiceAccess(AranDbContext db, IHttpContextAccessor context, IAuthorizationService authorization)
{
    public async Task<Guid> RequireAsync(bool administrator, CancellationToken ct)
    {
        var principal = context.HttpContext?.User;
        var subjects = principal?.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var user) || user == Guid.Empty)
            throw new UnauthorizedAccessException();
        var policy = administrator ? "SharedAdmin" : "NearFixServiceProvider";
        var code = administrator ? "admin" : "service_provider";
        var scope = administrator ? "shared" : "nearfix";
        if (!(await authorization.AuthorizeAsync(principal!, null, policy)).Succeeded
            || !await db.Users.AnyAsync(x => x.UserId == user && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == user && x.Role.RoleCode == code && x.Role.Scope == scope, ct))
            throw new UnauthorizedAccessException();
        return user;
    }
}

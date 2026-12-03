using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;

namespace Aran.IntegrationTests;

/// <summary>
/// Test-only RoleScope handler: validates role claims without auth-schema DB lookups.
/// </summary>
public sealed class TestRoleScopeAuthorizationHandler : AuthorizationHandler<RoleScopeRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        RoleScopeRequirement requirement)
    {
        var roles = context.User.FindAll("role")
            .Select(c => c.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (roles.Contains(requirement.RoleCode))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

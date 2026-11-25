using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;

namespace Aran.Api.Infrastructure.Security;

public sealed record RoleScopeRequirement(string RoleCode, string Scope)
    : IAuthorizationRequirement;

public sealed class RoleScopeAuthorizationHandler
    : AuthorizationHandler<RoleScopeRequirement>
{
    private const string RoleClaimType = "role";
    private const string RoleScopesClaimType = "role_scopes";

    private static readonly IReadOnlyDictionary<string, string> AllowedRoleScopes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["admin"] = "shared",
            ["normal_user"] = "shared",
            ["service_provider"] = "nearfix",
            ["donor"] = "rescuelink",
            ["volunteer"] = "rescuelink"
        };

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        RoleScopeRequirement requirement)
    {
        if (!TryReadConsistentRoleScopes(context.User, out var roleScopes))
        {
            return Task.CompletedTask;
        }

        if (roleScopes.Contains((requirement.RoleCode, requirement.Scope)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    private static bool TryReadConsistentRoleScopes(
        ClaimsPrincipal principal,
        out HashSet<(string RoleCode, string Scope)> roleScopes)
    {
        roleScopes = new HashSet<(string RoleCode, string Scope)>();
        var roleClaims = principal.FindAll(RoleClaimType).ToArray();
        var roleScopeClaims = principal.FindAll(RoleScopesClaimType).ToArray();

        if (roleClaims.Length == 0 || roleScopeClaims.Length == 0)
        {
            return false;
        }

        var roleCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claim in roleClaims)
        {
            if (string.IsNullOrWhiteSpace(claim.Value) ||
                !AllowedRoleScopes.ContainsKey(claim.Value) ||
                !roleCodes.Add(claim.Value))
            {
                return false;
            }
        }

        foreach (var claim in roleScopeClaims)
        {
            if (!TryParseRoleScope(claim.Value, out var roleCode, out var scope) ||
                !AllowedRoleScopes.TryGetValue(roleCode, out var expectedScope) ||
                !string.Equals(scope, expectedScope, StringComparison.Ordinal) ||
                !roleScopes.Add((roleCode, scope)))
            {
                return false;
            }
        }

        return roleCodes.SetEquals(roleScopes.Select(pair => pair.RoleCode));
    }

    private static bool TryParseRoleScope(
        string claimValue,
        out string roleCode,
        out string scope)
    {
        roleCode = string.Empty;
        scope = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(claimValue);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var foundRoleCode = false;
            var foundScope = false;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.NameEquals("roleCode"))
                {
                    if (foundRoleCode || property.Value.ValueKind != JsonValueKind.String)
                    {
                        return false;
                    }

                    roleCode = property.Value.GetString() ?? string.Empty;
                    foundRoleCode = true;
                }
                else if (property.NameEquals("scope"))
                {
                    if (foundScope || property.Value.ValueKind != JsonValueKind.String)
                    {
                        return false;
                    }

                    scope = property.Value.GetString() ?? string.Empty;
                    foundScope = true;
                }
                else
                {
                    return false;
                }
            }

            return foundRoleCode && foundScope &&
                   !string.IsNullOrWhiteSpace(roleCode) &&
                   !string.IsNullOrWhiteSpace(scope);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

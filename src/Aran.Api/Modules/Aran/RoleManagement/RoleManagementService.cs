using System.ComponentModel.DataAnnotations;
using System.Data;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aran.Api.Services;

// Persisted checks protect this module only. Existing JWT claims elsewhere remain valid
// for the configured 15-minute token lifetime plus 30 seconds of clock skew.
public sealed class RoleManagementService(AranDbContext db, TimeProvider clock,
    IHttpContextAccessor httpContext, IAuthorizationService authorization) : IRoleCatalog, IRoleManagementService, IDonorSelfActivation
{
    public async Task<RoleResponse[]> GetAsync(CancellationToken cancellationToken = default)
    {
        Identity();
        return await db.Roles.AsNoTracking().OrderBy(x => x.RoleCode).ThenBy(x => x.RoleId)
            .Select(x => new RoleResponse(x.RoleId, x.RoleCode, x.Scope)).ToArrayAsync(cancellationToken);
    }

    public async Task<AssignedRoleResponse[]> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await TargetAsync(userId, cancellationToken);
        return await db.UserRoles.AsNoTracking().Where(x => x.UserId == userId)
            .OrderBy(x => x.Role.RoleCode).ThenBy(x => x.RoleId)
            .Select(x => new AssignedRoleResponse(x.RoleId, x.Role.RoleCode, x.Role.Scope, x.AssignedAt))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<AssignedRoleResponse> AssignAsync(Guid userId, AssignRoleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Role assignment requires its own transaction boundary.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var admin = await RequireAdminAsync(cancellationToken);
        if (admin == userId) throw new UnauthorizedAccessException("Administrator self-modification is prohibited.");
        var status = await TargetAsync(userId, cancellationToken);
        var role = await RoleAsync(request.RoleId, cancellationToken);
        if (role.RoleCode == "admin") throw new UnauthorizedAccessException("Administrator role assignment is prohibited.");
        if (!((role.RoleCode == "normal_user" && role.Scope == "shared") || (role.RoleCode == "donor" && role.Scope == "rescuelink")))
            throw new RoleManagementConflictException("This role cannot be assigned directly. Eligible roles require Role Applications approval.");
        if (status != "active") throw new RoleManagementConflictException("The target account must be active.");
        if (await db.RoleApplications.AnyAsync(x => x.UserId == userId && x.RoleId == role.RoleId && x.Status == RoleApplicationStatus.Pending, cancellationToken))
            throw new RoleManagementConflictException("A pending application conflicts with this assignment.");

        // Parameterized targeted SQL preserves other modules' tracked changes. The composite
        // primary key arbitrates duplicates; serializable isolation protects eligibility reads.
        var now = clock.GetUtcNow();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier("user_roles", "public");
        command.CommandText = $"INSERT INTO {table} (user_id, role_id, assigned_at) VALUES (@user, @role, @now) ON CONFLICT (user_id, role_id) DO NOTHING";
        foreach (var (name, value) in new (string, object)[] { ("user", userId), ("role", role.RoleId), ("now", now) })
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new RoleManagementConflictException("The role is already assigned.");
        await transaction.CommitAsync(cancellationToken);
        return new(role.RoleId, role.RoleCode, role.Scope, now);
    }

    public async Task<AssignedRoleResponse> ActivateDonorAsync(CancellationToken cancellationToken = default)
    {
        var userId = Identity();
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Donor activation requires its own transaction boundary.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (await TargetAsync(userId, cancellationToken) != "active")
            throw new RoleManagementConflictException("The account must be active.");
        var roles = await db.UserRoles.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => new { x.Role.RoleCode, x.Role.Scope }).ToArrayAsync(cancellationToken);
        // Admin accounts are kept separate from public user roles.
        if (roles.Any(x => x.RoleCode == "admin"))
            throw new UnauthorizedAccessException("Administrator accounts cannot activate public roles.");
        if (!roles.Any(x => x.RoleCode == "normal_user" && x.Scope == "shared"))
            throw new RoleManagementConflictException("A normal user account is required to become a donor.");
        var role = await db.Roles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RoleCode == "donor" && x.Scope == "rescuelink", cancellationToken)
            ?? throw new RoleManagementNotFoundException();

        var existing = await db.UserRoles.AsNoTracking()
            .Where(x => x.UserId == userId && x.RoleId == role.RoleId)
            .Select(x => (DateTimeOffset?)x.AssignedAt).SingleOrDefaultAsync(cancellationToken);
        if (existing is { } assignedAt)
        {
            // Idempotent: repeating activation is not an error for the user.
            await transaction.CommitAsync(cancellationToken);
            return new(role.RoleId, role.RoleCode, role.Scope, assignedAt);
        }

        var now = clock.GetUtcNow();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier("user_roles", "public");
        command.CommandText = $"INSERT INTO {table} (user_id, role_id, assigned_at) VALUES (@user, @role, @now) ON CONFLICT (user_id, role_id) DO NOTHING";
        foreach (var (name, value) in new (string, object)[] { ("user", userId), ("role", role.RoleId), ("now", now) })
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(role.RoleId, role.RoleCode, role.Scope, now);
    }

    public async Task RemoveAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
    {
        var admin = await RequireAdminAsync(cancellationToken);
        if (admin == userId) throw new UnauthorizedAccessException("Administrator self-modification is prohibited.");
        await TargetAsync(userId, cancellationToken);
        var role = await RoleAsync(roleId, cancellationToken);
        if (role.RoleCode == "admin") throw new UnauthorizedAccessException("Administrator role removal is prohibited.");
        if (!await db.UserRoles.AnyAsync(x => x.UserId == userId && x.RoleId == roleId, cancellationToken))
            throw new RoleManagementNotFoundException();
        // No delete is issued, including for unknown future roles. Responsibility checks
        // must be approved and implemented before any successful removal is possible.
        throw new RoleManagementConflictException(role.RoleCode == "normal_user"
            ? "The basic normal_user role must be preserved."
            : "Role removal is unavailable until authoritative responsibility checks are implemented.");
    }

    private Guid Identity()
    {
        var subjects = httpContext.HttpContext?.User.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty)
            throw new UnauthorizedAccessException("A valid authenticated subject is required.");
        return id;
    }

    private async Task<Guid> RequireAdminAsync(CancellationToken cancellationToken)
    {
        var id = Identity();
        if (!(await authorization.AuthorizeAsync(httpContext.HttpContext!.User, null, "SharedAdmin")).Succeeded
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", cancellationToken)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", cancellationToken))
            throw new UnauthorizedAccessException("Current administrator eligibility is required.");
        return id;
    }

    private async Task<string> TargetAsync(Guid id, CancellationToken cancellationToken)
    {
        ValidateId(id);
        return await db.Users.Where(x => x.UserId == id).Select(x => x.AccountStatus).SingleOrDefaultAsync(cancellationToken)
            ?? throw new RoleManagementNotFoundException();
    }

    private async Task<Role> RoleAsync(Guid id, CancellationToken cancellationToken)
    {
        ValidateId(id);
        return await db.Roles.AsNoTracking().SingleOrDefaultAsync(x => x.RoleId == id, cancellationToken)
            ?? throw new RoleManagementNotFoundException();
    }

    private static void ValidateId(Guid id)
    {
        if (id == Guid.Empty) throw new ValidationException("IDs must be non-empty UUIDs.");
    }
}

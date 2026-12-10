using System.Data;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aran.Api.Services;

public static class DemoteAdminCommand
{
    public static readonly Guid TargetId = Guid.Parse("6a1ef2df-0cbf-4659-bf5d-dd27ed1ea08e");
    public const string TargetEmail = "olympustest@example.com";
    public static bool IsConfirmation(string? value) => string.Equals(value, "DEMOTE ADMIN", StringComparison.Ordinal);

    public static async Task<int> RunAsync(AranDbContext db, IAuditLogWriter audit, TimeProvider clock,
        string connectionString, CancellationToken ct = default)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Demotion requires an interactive terminal.");
            return 2;
        }
        try
        {
            await db.Database.OpenConnectionAsync(ct);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT current_user = 'postgres' AND session_user = 'postgres' AND EXISTS (SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls)";
            if (await command.ExecuteScalarAsync(ct) is not true)
            {
                Console.Error.WriteLine("Demotion requires the trusted postgres database operator.");
                return 1;
            }
            var user = await db.Users.AsNoTracking().Include(x => x.UserRoles).ThenInclude(x => x.Role)
                .SingleOrDefaultAsync(x => x.UserId == TargetId && x.NormalizedLoginIdentifier == TargetEmail, ct);
            if (user is null || !user.UserRoles.Any(x => x.Role.RoleCode == "admin" && x.Role.Scope == "shared") ||
                !user.UserRoles.Any(x => x.Role.RoleCode == "normal_user" && x.Role.Scope == "shared"))
            {
                Console.Error.WriteLine("The target account or required roles do not match; no changes were made.");
                return 1;
            }
            var target = new NpgsqlConnectionStringBuilder(connectionString);
            Console.WriteLine($"Target database: {target.Host} / {target.Database}");
            Console.WriteLine($"Target user: {user.UserId} / {user.LoginIdentifier}");
            Console.WriteLine("Remove shared admin role and revoke all admin sessions; retain normal user account.");
            Console.Write("Type DEMOTE ADMIN to confirm: ");
            if (!IsConfirmation(Console.ReadLine()))
            {
                Console.WriteLine("Demotion cancelled.");
                return 1;
            }
            await new AdminDemotionService(db, audit, clock).DemoteAsync(ct);
            Console.WriteLine("Admin role removed and admin sessions revoked.");
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 1; }
        catch (Exception)
        {
            Console.Error.WriteLine("Demotion could not be completed; no changes were committed.");
            return 1;
        }
    }
}

/// <summary>Trusted terminal operation for the specifically approved test account.</summary>
public sealed class AdminDemotionService(AranDbContext db, IAuditLogWriter audit, TimeProvider clock)
{
    public async Task DemoteAsync(CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var adminRole = db.Database.IsNpgsql()
            ? await db.Roles.FromSqlInterpolated($"SELECT * FROM public.roles WHERE role_code = {"admin"} AND scope = {"shared"} FOR UPDATE").SingleAsync(ct)
            : await db.Roles.SingleAsync(x => x.RoleCode == "admin" && x.Scope == "shared", ct);
        await AuthenticationLock.UserAsync(db, DemoteAdminCommand.TargetId, ct);
        var user = await db.Users.SingleOrDefaultAsync(x => x.UserId == DemoteAdminCommand.TargetId && x.NormalizedLoginIdentifier == DemoteAdminCommand.TargetEmail, ct)
            ?? throw new InvalidOperationException("Target account mismatch.");
        var admin = await db.UserRoles.SingleOrDefaultAsync(x => x.UserId == user.UserId && x.RoleId == adminRole.RoleId, ct)
            ?? throw new InvalidOperationException("Admin assignment missing.");
        if (!await db.UserRoles.AnyAsync(x => x.UserId == user.UserId && x.Role.RoleCode == "normal_user" && x.Role.Scope == "shared", ct))
            throw new InvalidOperationException("Normal user role missing.");
        var now = clock.GetUtcNow().UtcDateTime;
        var sessions = await db.AdminSessions.Where(x => x.UserId == user.UserId).ToListAsync(ct);
        foreach (var session in sessions.Where(x => x.RevokedAtUtc == null))
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = "admin_demoted";
            audit.Stage(new(null, AuditModule.Shared, AuditAction.Updated, AuditEntityType.User, user.UserId,
                NewValues: JsonSerializer.SerializeToElement(new { adminSessionRevoked = true })), ct);
        }
        var sessionIds = sessions.Select(x => x.SessionId).ToArray();
        var tokens = await db.AdminSessionRefreshTokens.Where(x => sessionIds.Contains(x.SessionId) && x.ConsumedAtUtc == null).ToListAsync(ct);
        foreach (var token in tokens) token.ConsumedAtUtc = now;
        db.UserRoles.Remove(admin);
        audit.Stage(new(null, AuditModule.Shared, AuditAction.RoleRemoved, AuditEntityType.UserRole, user.UserId,
            OldValues: JsonSerializer.SerializeToElement(new { roleCode = "admin", scope = "shared" })), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

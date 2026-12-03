using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class AuditLogService(AranDbContext db, TimeProvider clock,
    IHttpContextAccessor? httpContext = null) : IAuditLogWriter, IAuditLogReader
{
    public Guid Stage(AuditLogWriteRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (request.ActorUserId == Guid.Empty || request.EntityId == Guid.Empty ||
            !Enum.IsDefined(request.Module) || !Enum.IsDefined(request.Action) || !Enum.IsDefined(request.EntityType))
            throw new ValidationException("Audit identifiers and event classifications must be valid.");
        var oldValues = AuditChangeProtection.Serialize(request.OldValues, request.Module, request.Action, request.EntityType);
        var newValues = AuditChangeProtection.Serialize(request.NewValues, request.Module, request.Action, request.EntityType);
        var entry = new AuditLog(request, oldValues, newValues, clock.GetUtcNow().UtcDateTime);
        cancellationToken.ThrowIfCancellationRequested();
        db.AuditLogs.Add(entry);
        return entry.AuditId;
    }

    public async Task<AuditLogPage> GetAsync(AuditLogQuery query, CancellationToken cancellationToken = default)
    {
        await CheckReaderAsync(cancellationToken);
        ArgumentNullException.ThrowIfNull(query);
        Validator.ValidateObject(query, new ValidationContext(query), validateAllProperties: true);
        var logs = db.AuditLogs.AsNoTracking();
        if (query.ActorUserId.HasValue) logs = logs.Where(x => x.ActorUserId == query.ActorUserId.Value);
        if (query.Module.HasValue) logs = logs.Where(x => x.Module == query.Module.Value);
        if (query.Action.HasValue) logs = logs.Where(x => x.Action == query.Action.Value);
        if (query.EntityType.HasValue) logs = logs.Where(x => x.EntityType == query.EntityType.Value);
        if (query.EntityId.HasValue) logs = logs.Where(x => x.EntityId == query.EntityId.Value);
        if (query.From.HasValue)
        {
            var from = query.From.Value.UtcDateTime;
            logs = logs.Where(x => x.CreatedAt >= from);
        }
        if (query.To.HasValue)
        {
            var to = query.To.Value.UtcDateTime;
            logs = logs.Where(x => x.CreatedAt <= to);
        }
        var count = await logs.LongCountAsync(cancellationToken);
        var entries = await logs.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.AuditId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return new AuditLogPage(entries.Select(ToResponse).ToList(), query.Page, query.PageSize, count);
    }

    public async Task<AuditLogResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await CheckReaderAsync(cancellationToken);
        if (id == Guid.Empty) throw new ValidationException("Audit ID must be a non-empty UUID.");
        var entry = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.AuditId == id, cancellationToken);
        return entry is null ? null : ToResponse(entry);
    }

    private static AuditLogResponse ToResponse(AuditLog entry) => new(entry.AuditId, entry.ActorUserId,
        entry.Module, entry.Action, entry.EntityType, entry.EntityId,
        AuditChangeProtection.Read(entry.OldValues, entry.Module, entry.Action, entry.EntityType),
        AuditChangeProtection.Read(entry.NewValues, entry.Module, entry.Action, entry.EntityType), entry.CreatedAt);

    private async Task CheckReaderAsync(CancellationToken ct)
    {
        // The HTTP reader has to verify persisted eligibility after JWT role revocation.
        // The optional accessor preserves existing non-HTTP audit writer consumers.
        if (httpContext is null) return;
        var subjects = httpContext.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id
                && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct))
            throw new UnauthorizedAccessException("Admin audit access denied.");
    }
}

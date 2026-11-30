using System.Data;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed record TransportRateResponse(decimal? RateLkrPerKm, Guid? Version, DateTime? UpdatedAtUtc);
public sealed record TransportRateUpdate([property: Required] decimal? RateLkrPerKm);

public sealed class TransportSettingService(AranDbContext db, AuditLogService audit,
    IHttpContextAccessor context, TimeProvider clock)
{
    public static readonly Guid SettingId = Guid.Parse("d47a012a-46fa-45b9-9751-e9e8e5f81561");

    public async Task<TransportRateResponse> ReadAsync(CancellationToken ct)
    {
        var setting = await db.TransportSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SettingId == SettingId, ct);
        return setting is null ? new(null, null, null)
            : new(setting.RateLkrPerKm, setting.Version, setting.UpdatedAtUtc);
    }

    public async Task<TransportRateResponse> ReadAdminAsync(CancellationToken ct)
    {
        _ = await RequireAdminAsync(ct);
        return await ReadAsync(ct);
    }

    public async Task<TransportRateResponse> UpdateAsync(TransportRateUpdate update, CancellationToken ct)
    {
        if (update.RateLkrPerKm is not decimal rate || rate is < 0 or > 9999999999.99m
            || decimal.Round(rate, 2) != rate)
            throw new BookingProblem(400, "Invalid transport rate.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await RequireAdminAsync(ct);
        var setting = await db.TransportSettings.SingleOrDefaultAsync(x => x.SettingId == SettingId, ct);
        var oldRate = setting?.RateLkrPerKm;
        var now = clock.GetUtcNow().UtcDateTime;
        if (setting is null)
        {
            setting = new TransportSetting { SettingId = SettingId };
            db.TransportSettings.Add(setting);
        }
        setting.RateLkrPerKm = rate;
        setting.Version = Guid.NewGuid();
        setting.UpdatedByUserId = actor;
        setting.UpdatedAtUtc = now;
        audit.Stage(new AuditLogWriteRequest(actor, AuditModule.NearFix, AuditAction.Updated,
            AuditEntityType.TransportSetting, SettingId,
            oldRate.HasValue ? JsonSerializer.SerializeToElement(new { rateLkrPerKm = oldRate.Value }) : null,
            JsonSerializer.SerializeToElement(new { rateLkrPerKm = rate })), ct);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(setting.RateLkrPerKm, setting.Version, setting.UpdatedAtUtc);
    }

    private async Task<Guid> RequireAdminAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var actor)
            || actor == Guid.Empty
            || !await db.Users.AnyAsync(x => x.UserId == actor && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == actor
                && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct))
            throw new BookingProblem(403, "Administrator access required.");
        return actor;
    }
}

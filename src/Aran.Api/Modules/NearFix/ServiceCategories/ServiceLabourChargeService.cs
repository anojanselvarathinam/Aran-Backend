using System.Data;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public sealed class ServiceLabourChargeService(AranDbContext db, IHttpContextAccessor context,
    TimeProvider clock, AuditLogService audit)
{
    private async Task<Guid> AdminAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id
                && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct))
            throw new UnauthorizedAccessException("Active Admin access is required.");
        return id;
    }

    public async Task<LabourChargeResponse> ReadAsync(Guid serviceId, CancellationToken ct)
    {
        await AdminAsync(ct);
        if (serviceId == Guid.Empty) throw new ValidationException("Service ID must be a non-empty UUID.");
        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ServiceId == serviceId, ct)
            ?? throw new ServiceCatalogNotFoundException();
        var effective = service.LabourPriceVersionId is Guid version
            ? await db.ServiceLabourChargeVersions.AsNoTracking().Where(x => x.VersionId == version)
                .Select(x => (DateTime?)x.EffectiveAtUtc).SingleOrDefaultAsync(ct) : null;
        return new(serviceId, service.FixedLabourChargeLkr, service.LabourPriceVersionId, effective);
    }

    public async Task<LabourChargeResponse> UpdateAsync(Guid serviceId,
        LabourChargeUpdateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (serviceId == Guid.Empty) throw new ValidationException("Service ID must be a non-empty UUID.");
        if (request.AmountLkr is not decimal amount || amount <= 0m || amount > 9999999999.99m
            || decimal.Round(amount, 2) != amount)
            throw new ValidationException("Labour charge must be a positive LKR amount with at most two decimal places.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await AdminAsync(ct);
        var service = db.Database.IsNpgsql()
            ? await db.Services.FromSqlInterpolated($"SELECT * FROM nearfix.services WHERE service_id = {serviceId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.Services.SingleOrDefaultAsync(x => x.ServiceId == serviceId, ct);
        if (service is null) throw new ServiceCatalogNotFoundException();

        var oldAmount = service.FixedLabourChargeLkr;
        var now = clock.GetUtcNow().UtcDateTime;
        var latest = await db.ServiceLabourChargeVersions.AsNoTracking()
            .Where(x => x.ServiceId == serviceId).OrderByDescending(x => x.EffectiveAtUtc)
            .ThenByDescending(x => x.VersionId).Select(x => (DateTime?)x.EffectiveAtUtc)
            .FirstOrDefaultAsync(ct);
        if (latest is DateTime previous && now <= previous) now = previous.AddTicks(10);
        var version = new ServiceLabourChargeVersion { VersionId = Guid.NewGuid(), ServiceId = serviceId,
            AmountLkr = amount, ChangedByAdminUserId = admin, EffectiveAtUtc = now };
        db.ServiceLabourChargeVersions.Add(version);
        service.FixedLabourChargeLkr = amount;
        service.LabourPriceVersionId = version.VersionId;
        service.UpdatedAt = now < service.UpdatedAt ? service.UpdatedAt : now;
        var oldValues = oldAmount is decimal oldValue
            ? JsonSerializer.SerializeToElement(new { fixedLabourChargeLkr = oldValue }) : (JsonElement?)null;
        audit.Stage(new(admin, AuditModule.NearFix, oldAmount.HasValue ? AuditAction.Updated : AuditAction.Created,
            AuditEntityType.ServiceLabourCharge, serviceId, oldValues,
            JsonSerializer.SerializeToElement(new { fixedLabourChargeLkr = amount })), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(serviceId, amount, version.VersionId, now);
    }

    public async Task<LabourChargeHistoryItem[]> HistoryAsync(Guid serviceId, CancellationToken ct)
    {
        await AdminAsync(ct);
        if (serviceId == Guid.Empty) throw new ValidationException("Service ID must be a non-empty UUID.");
        if (!await db.Services.AnyAsync(x => x.ServiceId == serviceId, ct))
            throw new ServiceCatalogNotFoundException();
        return await db.ServiceLabourChargeVersions.AsNoTracking().Where(x => x.ServiceId == serviceId)
            .OrderByDescending(x => x.EffectiveAtUtc).ThenByDescending(x => x.VersionId)
            .Select(x => new LabourChargeHistoryItem(x.VersionId, x.ServiceId, x.AmountLkr,
                x.ChangedByAdminUserId, x.EffectiveAtUtc)).ToArrayAsync(ct);
    }
}

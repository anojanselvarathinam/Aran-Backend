using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderSchedule
{
    public Guid ProviderId { get; set; }
    public int WorkingDaysMask { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public string TimeZone { get; set; } = "";
    public bool VacationEnabled { get; set; }
    public DateOnly? VacationStart { get; set; }
    public DateOnly? VacationEnd { get; set; }
    public bool EmergencyPause { get; set; }
    public long Version { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed record SetProviderScheduleRequest(int WorkingDaysMask, TimeOnly StartTime,
    TimeOnly EndTime, string TimeZone, bool VacationEnabled, DateOnly? VacationStart,
    DateOnly? VacationEnd, bool EmergencyPause, long Version);

public sealed class ProviderScheduleService(AranDbContext db, NearFixServiceAccess access,
    ProviderAvailabilityStore store, TimeProvider clock)
{
    public static bool IsAvailable(ProviderSchedule? schedule, DateTimeOffset now)
    {
        if (schedule is null) return true;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return false; }
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var date = DateOnly.FromDateTime(local.DateTime);
        if (schedule.EmergencyPause || (schedule.VacationEnabled &&
            (!schedule.VacationStart.HasValue || date >= schedule.VacationStart.Value) &&
            (!schedule.VacationEnd.HasValue || date <= schedule.VacationEnd.Value))) return false;
        var day = ((int)local.DayOfWeek + 6) % 7;
        var time = TimeOnly.FromDateTime(local.DateTime);
        return (schedule.WorkingDaysMask & (1 << day)) != 0 &&
            time >= schedule.StartTime && time < schedule.EndTime;
    }

    public static void Validate(SetProviderScheduleRequest request)
    {
        if (request.WorkingDaysMask is < 1 or > 127 || request.StartTime >= request.EndTime ||
            request.Version < 0 || string.IsNullOrWhiteSpace(request.TimeZone) || request.TimeZone.Length > 100 ||
            request.VacationStart.HasValue != request.VacationEnd.HasValue ||
            request.VacationStart > request.VacationEnd)
            throw new ValidationException("Invalid schedule.");
        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(request.TimeZone, out _))
            throw new ValidationException("An IANA time zone is required.");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new ValidationException("Invalid time zone."); }
    }

    private async Task<Provider> OwnedAsync(bool locked, CancellationToken ct)
    {
        var user = await access.RequireAsync(false, ct);
        var id = await db.Providers.Where(x => x.UserId == user && x.IsActive &&
            x.VerificationStatus == ProviderVerificationStatus.Verified)
            .Select(x => (Guid?)x.ProviderId).SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException();
        var provider = locked ? await store.LockAsync(id, ct) : await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == id, ct);
        if (provider is null || provider.UserId != user || !provider.IsActive ||
            provider.VerificationStatus != ProviderVerificationStatus.Verified) throw new UnauthorizedAccessException();
        return provider;
    }

    public async Task<ProviderSchedule?> MineAsync(CancellationToken ct)
    {
        var provider = await OwnedAsync(false, ct);
        return await db.Set<ProviderSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.ProviderId == provider.ProviderId, ct);
    }

    public async Task<ProviderSchedule> SetAsync(SetProviderScheduleRequest request, CancellationToken ct)
    {
        Validate(request);
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var provider = await OwnedAsync(true, ct);
        var item = await db.Set<ProviderSchedule>().SingleOrDefaultAsync(x => x.ProviderId == provider.ProviderId, ct);
        if ((item?.Version ?? 0) != request.Version) throw new ServiceCatalogConflictException("Schedule changed; reload and retry.");
        if (item is null) { item = new ProviderSchedule { ProviderId = provider.ProviderId }; db.Add(item); }
        item.WorkingDaysMask = request.WorkingDaysMask; item.StartTime = request.StartTime; item.EndTime = request.EndTime;
        item.TimeZone = request.TimeZone; item.VacationEnabled = request.VacationEnabled;
        item.VacationStart = request.VacationStart; item.VacationEnd = request.VacationEnd;
        item.EmergencyPause = request.EmergencyPause; item.Version++; item.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return item;
    }
}

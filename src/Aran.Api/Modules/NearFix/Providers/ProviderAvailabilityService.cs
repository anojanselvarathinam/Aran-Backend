using System.ComponentModel.DataAnnotations;
using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class SetAvailabilityRequest
{
    [Required, RegularExpression("^(Available|Offline)$")]
    public string Status { get; init; } = string.Empty;
}
public sealed record AvailabilityResponse(Guid ProviderId, string Status);
public sealed record ActiveProviderJobResponse(Guid ProviderId, Guid? ActiveJobId);
public sealed class ReviewProviderReactivationRequest
{
    [StringLength(1000)] public string? Notes { get; init; }
}

public interface IProviderAvailabilityService
{
    Task<AvailabilityResponse> MineAsync(CancellationToken ct);
    Task<AvailabilityResponse> PublicAsync(Guid id, CancellationToken ct);
    Task<AvailabilityResponse> SetAsync(SetAvailabilityRequest request, CancellationToken ct);
    Task<ActiveProviderJobResponse> ActiveJobAsync(CancellationToken ct);
    Task<AvailabilityResponse> ConfirmAsync(CancellationToken ct);
    Task<ProviderReactivationRequest> RequestReactivationAsync(CancellationToken ct);
    Task<ProviderReactivationRequest[]> RequestsAsync(int page, int pageSize, CancellationToken ct);
    Task<ProviderReactivationRequest> ReviewAsync(Guid id, bool approve, ReviewProviderReactivationRequest request, CancellationToken ct);
}

public sealed class ProviderAvailabilityService(AranDbContext db, NearFixServiceAccess access,
    IProviderJobState jobs, ProviderAvailabilityStore store, TimeProvider clock) : IProviderAvailabilityService
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<AvailabilityResponse> MineAsync(CancellationToken ct)
    {
        var provider = await OwnedAsync(false, ct);
        RequireVerifiedActive(provider);
        return await ResponseAsync(provider, ct);
    }

    public async Task<AvailabilityResponse> PublicAsync(Guid id, CancellationToken ct)
    {
        var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(x => x.ProviderId == id && x.IsActive
            && x.VerificationStatus == ProviderVerificationStatus.Verified, ct) ?? throw new ServiceCatalogNotFoundException();
        return await ResponseAsync(provider, ct);
    }

    public async Task<ActiveProviderJobResponse> ActiveJobAsync(CancellationToken ct)
    {
        var provider = await OwnedAsync(false, ct);
        RequireVerifiedActive(provider);
        var state = await jobs.ReadAsync(provider.ProviderId, ct);
        if (!state.IsKnown || state.ActiveJobId == Guid.Empty) throw new ProviderJobStateUnavailableException();
        return new(provider.ProviderId, state.ActiveJobId);
    }

    public async Task<AvailabilityResponse> SetAsync(SetAvailabilityRequest request, CancellationToken ct)
    {
        if (request.Status is not ("Available" or "Offline")) throw new ValidationException();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await OwnedAsync(true, ct);
        RequireVerifiedActive(provider);
        ProviderAvailabilityState.RequireNoWork(await jobs.ReadAsync(provider.ProviderId, ct));
        if (request.Status == "Offline")
        {
            if (provider.IsAvailable || provider.OfflineSinceUtc is null) ProviderAvailabilityStore.StartOfflineCycle(provider, Now);
        }
        else
        {
            provider.IsAvailable = true; provider.OfflineSinceUtc = null; provider.InactivityCycleId = null;
            provider.UpdatedAt = ServiceCatalog.Later(Now, provider.UpdatedAt);
        }
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return new(provider.ProviderId, request.Status);
    }

    public async Task<AvailabilityResponse> ConfirmAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await OwnedAsync(true, ct);
        RequireVerifiedActive(provider);
        ProviderAvailabilityState.RequireNoWork(await jobs.ReadAsync(provider.ProviderId, ct));
        if (provider.IsAvailable || provider.InactivityCycleId is null) throw new ServiceCatalogConflictException("No offline cycle exists.");
        var reminder = await db.ProviderInactivityReminders.SingleOrDefaultAsync(x => x.ProviderId == provider.ProviderId
            && x.CycleId == provider.InactivityCycleId && x.Status == "Submitted" && x.ConfirmedAtUtc == null, ct);
        if (reminder is not null)
        {
            reminder.ConfirmedAtUtc = Now;
            ProviderAvailabilityStore.StartOfflineCycle(provider, Now);
            await db.SaveChangesAsync(ct);
        }
        else if (!await db.ProviderInactivityReminders.AnyAsync(x => x.ProviderId == provider.ProviderId
            && x.Status == "Submitted" && x.ConfirmedAtUtc != null, ct))
            throw new ServiceCatalogConflictException("No submitted inactivity reminder is awaiting confirmation.");
        // Repeated confirmation after the reset is a no-op, not another deadline extension.
        await transaction.CommitAsync(ct);
        return new(provider.ProviderId, "Offline");
    }

    public async Task<ProviderReactivationRequest> RequestReactivationAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var provider = await OwnedAsync(true, ct);
        RequireInactivityDeactivation(provider);
        var existing = await db.ProviderReactivationRequests.SingleOrDefaultAsync(x => x.ProviderId == provider.ProviderId && x.Status == "Pending", ct);
        if (existing is not null) return existing;
        var request = new ProviderReactivationRequest { RequestId = Guid.NewGuid(), ProviderId = provider.ProviderId,
            CycleId = provider.InactivityCycleId!.Value, RequestedAtUtc = Now };
        db.ProviderReactivationRequests.Add(request);
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return request;
    }

    public async Task<ProviderReactivationRequest[]> RequestsAsync(int page, int pageSize, CancellationToken ct)
    {
        await access.RequireAsync(true, ct);
        if (page is < 1 or > 1000000 || pageSize is < 1 or > 100) throw new ValidationException();
        return await db.ProviderReactivationRequests.AsNoTracking().OrderBy(x => x.RequestedAtUtc).ThenBy(x => x.RequestId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
    }

    public async Task<ProviderReactivationRequest> ReviewAsync(Guid id, bool approve, ReviewProviderReactivationRequest request, CancellationToken ct)
    {
        if (request.Notes?.Length > 1000 || (!approve && string.IsNullOrWhiteSpace(request.Notes))) throw new ValidationException();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await access.RequireAsync(true, ct);
        var providerId = await db.ProviderReactivationRequests.Where(x => x.RequestId == id).Select(x => (Guid?)x.ProviderId)
            .SingleOrDefaultAsync(ct) ?? throw new ServiceCatalogNotFoundException();
        var provider = await store.LockAsync(providerId, ct) ?? throw new ServiceCatalogNotFoundException();
        var item = await db.ProviderReactivationRequests.SingleAsync(x => x.RequestId == id, ct);
        if (provider.UserId == admin) throw new UnauthorizedAccessException();
        if (item.Status != "Pending") throw new ServiceCatalogConflictException("Request already reviewed.");
        if (approve)
        {
            RequireInactivityDeactivation(provider);
            if (provider.VerificationStatus != ProviderVerificationStatus.Verified || provider.InactivityCycleId != item.CycleId
                || !await store.EligibleAccountAsync(provider.UserId, ct)) throw new ServiceCatalogConflictException("Provider is no longer eligible.");
            ProviderAvailabilityState.RequireNoWork(await jobs.ReadAsync(providerId, ct));
            provider.IsActive = true; provider.DeactivationReason = null;
            ProviderAvailabilityStore.StartOfflineCycle(provider, Now);
        }
        item.Status = approve ? "Approved" : "Rejected"; item.ReviewedBy = admin; item.ReviewedAtUtc = Now; item.ReviewNotes = request.Notes?.Trim();
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return item;
    }

    private async Task<Provider> OwnedAsync(bool locked, CancellationToken ct)
    {
        var user = await access.RequireAsync(false, ct);
        var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user, ct) ?? throw new UnauthorizedAccessException();
        if (locked) provider = await store.LockAsync(provider.ProviderId, ct) ?? throw new UnauthorizedAccessException();
        if (provider.UserId != user) throw new UnauthorizedAccessException();
        return provider;
    }
    private async Task<AvailabilityResponse> ResponseAsync(Provider provider, CancellationToken ct)
    {
        var status = ProviderAvailabilityState.Resolve(provider, await jobs.ReadAsync(provider.ProviderId, ct));
        if (status == "Unknown") throw new ProviderJobStateUnavailableException();
        if (status == "Available" && !await store.EligibleAccountAsync(provider.UserId, ct)) status = "Offline";
        if (status == "Available" && !await store.IsWithinScheduleAsync(provider.ProviderId, clock.GetUtcNow(), ct)) status = "Offline";
        return new(provider.ProviderId, status);
    }
    private static void RequireVerifiedActive(Provider provider)
    {
        if (!provider.IsActive || provider.VerificationStatus != ProviderVerificationStatus.Verified) throw new UnauthorizedAccessException();
    }
    private static void RequireInactivityDeactivation(Provider provider)
    {
        if (provider.IsActive || provider.DeactivationReason != "Inactivity" || provider.InactivityCycleId is null)
            throw new ServiceCatalogConflictException("Only inactivity deactivation can use this workflow.");
    }
}

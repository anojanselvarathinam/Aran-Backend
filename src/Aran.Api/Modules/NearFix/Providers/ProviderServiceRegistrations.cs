using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public interface IProviderServiceRegistrations
{
    Task<ServiceResponse[]> ListAsync(Guid providerId, CancellationToken ct = default);
    Task<ServiceResponse[]> ListMineAsync(CancellationToken ct = default);
    Task<ProviderServiceRegistrationResponse> RegisterAsync(Guid serviceId, CancellationToken ct = default);
    Task RemoveAsync(Guid serviceId, CancellationToken ct = default);
}

public sealed class ProviderServiceRegistrations(AranDbContext db, NearFixServiceAccess access,
    IProviderService providers, TimeProvider clock) : IProviderServiceRegistrations
{
    public async Task<ServiceResponse[]> ListAsync(Guid providerId, CancellationToken ct = default)
    {
        ServiceCatalog.ValidateId(providerId);
        // Reuse the existing provider visibility boundary, including verification status.
        if (await providers.GetProviderByIdAsync(providerId, ct) is null) throw new ServiceCatalogNotFoundException();
        // The services customers can book: the provider's own choice, or by default every bookable
        // service of their approved categories (see ProviderOfferedServices).
        return await (await ProviderOfferedServices.QueryAsync(db, providerId, ct)).AsNoTracking()
            .OrderBy(x => x.Name).ThenBy(x => x.ServiceId)
            .Select(ServiceCatalog.Projection).ToArrayAsync(ct);
    }

    /// <summary>The services the signed-in provider has chosen in My Services (none means the default).</summary>
    public async Task<ServiceResponse[]> ListMineAsync(CancellationToken ct = default)
    {
        var providerId = await OwnedProviderAsync(ct);
        return await db.ProviderServices.AsNoTracking()
            .Where(x => x.ProviderId == providerId && x.IsActive && x.Service.IsActive && x.Service.Category.IsActive)
            .Select(x => x.Service).OrderBy(x => x.Name).ThenBy(x => x.ServiceId)
            .Select(ServiceCatalog.Projection).ToArrayAsync(ct);
    }

    public async Task<ProviderServiceRegistrationResponse> RegisterAsync(Guid serviceId, CancellationToken ct = default)
    {
        ServiceCatalog.ValidateId(serviceId);
        // PostgreSQL serializable isolation protects eligibility reads. The composite PK
        // arbitrates racing inserts; a serialization/unique failure is a retryable 409.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var providerId = await OwnedProviderAsync(ct);
        var service = await db.Services.AsNoTracking().Include(x => x.Category)
            .SingleOrDefaultAsync(x => x.ServiceId == serviceId, ct) ?? throw new ServiceCatalogNotFoundException();
        if (!service.IsActive || !service.Category.IsActive)
            throw new ServiceCatalogConflictException("The service or category is inactive.");
        var registration = await db.ProviderServices.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProviderId == providerId && x.ServiceId == serviceId, ct);
        if (registration?.IsActive == true) throw new ServiceCatalogConflictException("The service is already registered.");
        var now = ServiceCatalog.Later(clock.GetUtcNow().UtcDateTime, registration?.UpdatedAt ?? DateTime.MinValue);
        if (registration is null)
        {
            registration = new() { ProviderId = providerId, ServiceId = serviceId, IsActive = true, CreatedAt = now, UpdatedAt = now };
            db.ProviderServices.Add(registration);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            await db.ProviderServices.Where(x => x.ProviderId == providerId && x.ServiceId == serviceId && !x.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true).SetProperty(x => x.UpdatedAt, now), ct);
        }
        await transaction.CommitAsync(ct);
        return new(providerId, serviceId, true, registration.CreatedAt, now);
    }

    public async Task RemoveAsync(Guid serviceId, CancellationToken ct = default)
    {
        ServiceCatalog.ValidateId(serviceId);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var providerId = await OwnedProviderAsync(ct);
        var registration = await db.ProviderServices.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProviderId == providerId && x.ServiceId == serviceId, ct)
            ?? throw new ServiceCatalogNotFoundException();
        var now = ServiceCatalog.Later(clock.GetUtcNow().UtcDateTime, registration.UpdatedAt);
        if (registration.IsActive)
            await db.ProviderServices.Where(x => x.ProviderId == providerId && x.ServiceId == serviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false).SetProperty(x => x.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<Guid> OwnedProviderAsync(CancellationToken ct)
    {
        var user = await access.RequireAsync(false, ct);
        return await db.Providers.Where(x => x.UserId == user && x.IsActive).Select(x => (Guid?)x.ProviderId)
            .SingleOrDefaultAsync(ct) ?? throw new UnauthorizedAccessException();
    }
}

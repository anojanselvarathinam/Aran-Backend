using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Linq.Expressions;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public sealed class ServiceCatalog(AranDbContext db, NearFixServiceAccess access, TimeProvider clock) : IServiceCatalog
{
    internal static readonly Expression<Func<ServiceCatalogEntry, ServiceResponse>> Projection = x =>
        new ServiceResponse(x.ServiceId, x.CategoryId, x.Name, x.Description, x.IsActive, x.CreatedAt, x.UpdatedAt)
        { FixedLabourChargeLkr = x.FixedLabourChargeLkr, LabourPriceVersionId = x.LabourPriceVersionId };

    public async Task<ServiceResponse[]> ListAsync(Guid? categoryId, int page, int pageSize, CancellationToken ct = default)
    {
        ValidatePaging(page, pageSize);
        if (categoryId.HasValue) ValidateId(categoryId.Value);
        return await Visible().Where(x => !categoryId.HasValue || x.CategoryId == categoryId)
            .OrderBy(x => x.Name).ThenBy(x => x.ServiceId).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(Projection).ToArrayAsync(ct);
    }

    public async Task<ServiceResponse> GetAsync(Guid id, CancellationToken ct = default)
    {
        ValidateId(id);
        return await Visible().Where(x => x.ServiceId == id).Select(Projection).SingleOrDefaultAsync(ct)
            ?? throw new ServiceCatalogNotFoundException();
    }

    public async Task<ServiceResponse> CreateAsync(SaveServiceRequest request, CancellationToken ct = default)
    {
        Validate(request);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await access.RequireAsync(true, ct);
        await RequireCategoryAsync(request.CategoryId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var entry = new ServiceCatalogEntry { ServiceId = Guid.NewGuid(), CategoryId = request.CategoryId,
            Name = request.Name.Trim(), Description = request.Description?.Trim(), IsActive = request.IsActive,
            CreatedAt = now, UpdatedAt = now };
        db.Services.Add(entry);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(entry.ServiceId, entry.CategoryId, entry.Name, entry.Description, entry.IsActive, now, now);
    }

    public async Task<ServiceResponse> UpdateAsync(Guid id, SaveServiceRequest request, CancellationToken ct = default)
    {
        ValidateId(id); Validate(request);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await access.RequireAsync(true, ct);
        await RequireCategoryAsync(request.CategoryId, ct);
        var existing = await db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ServiceId == id, ct)
            ?? throw new ServiceCatalogNotFoundException();
        var now = Later(clock.GetUtcNow().UtcDateTime, existing.UpdatedAt);
        var name = request.Name.Trim(); var description = request.Description?.Trim();
        await db.Services.Where(x => x.ServiceId == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Name, name).SetProperty(x => x.Description, description)
            .SetProperty(x => x.CategoryId, request.CategoryId).SetProperty(x => x.IsActive, request.IsActive)
            .SetProperty(x => x.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return new ServiceResponse(id, request.CategoryId, name, description, request.IsActive, existing.CreatedAt, now)
            { FixedLabourChargeLkr = existing.FixedLabourChargeLkr,
                LabourPriceVersionId = existing.LabourPriceVersionId };
    }

    public async Task DeactivateAsync(Guid id, CancellationToken ct = default)
    {
        ValidateId(id);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await access.RequireAsync(true, ct);
        var existing = await db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ServiceId == id, ct)
            ?? throw new ServiceCatalogNotFoundException();
        var now = Later(clock.GetUtcNow().UtcDateTime, existing.UpdatedAt);
        if (existing.IsActive)
            await db.Services.Where(x => x.ServiceId == id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsActive, false).SetProperty(x => x.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
    }

    private IQueryable<ServiceCatalogEntry> Visible() => db.Services.AsNoTracking().Where(x => x.IsActive && x.Category.IsActive);
    private async Task RequireCategoryAsync(Guid id, CancellationToken ct)
    {
        var category = await db.ServiceCategories.AsNoTracking().SingleOrDefaultAsync(x => x.CategoryId == id, ct)
            ?? throw new ServiceCatalogNotFoundException();
        if (!category.IsActive) throw new ServiceCatalogConflictException("The category is inactive.");
    }
    private static void Validate(SaveServiceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validator.ValidateObject(request, new ValidationContext(request), true);
        ValidateId(request.CategoryId);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ValidationException("A service name is required.");
    }
    internal static void ValidateId(Guid id)
    {
        if (id == Guid.Empty) throw new ValidationException("IDs must be non-empty UUIDs.");
    }
    internal static void ValidatePaging(int page, int pageSize)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100)
            throw new ValidationException("Page must be 1-1000000 and page size must be 1-100.");
    }
    internal static DateTime Later(DateTime now, DateTime previous) => now < previous ? previous : now;
}

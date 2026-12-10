using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public sealed class SaveServiceRequest
{
    [Required, StringLength(150, MinimumLength = 1)] public string Name { get; init; } = string.Empty;
    [StringLength(2000)] public string? Description { get; init; }
    public Guid CategoryId { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record ServiceResponse(Guid ServiceId, Guid CategoryId, string Name, string? Description,
    bool IsActive, DateTime CreatedAt, DateTime UpdatedAt)
{
    public decimal? FixedLabourChargeLkr { get; init; }
    public Guid? LabourPriceVersionId { get; init; }
}

public sealed class LabourChargeUpdateRequest
{
    [Required, Range(typeof(decimal), "0.01", "9999999999.99")]
    public decimal? AmountLkr { get; init; }
}

public sealed record LabourChargeResponse(Guid ServiceId, decimal? AmountLkr,
    Guid? VersionId, DateTime? EffectiveAtUtc);
public sealed record LabourChargeHistoryItem(Guid VersionId, Guid ServiceId,
    decimal AmountLkr, Guid ChangedByAdminUserId, DateTime EffectiveAtUtc);

public sealed class RegisterProviderServiceRequest
{
    public Guid ServiceId { get; init; }
}

public sealed record ProviderServiceRegistrationResponse(Guid ProviderId, Guid ServiceId,
    bool IsActive, DateTime CreatedAt, DateTime UpdatedAt);

public interface IServiceCatalog
{
    Task<ServiceResponse[]> ListAsync(Guid? categoryId, int page, int pageSize, CancellationToken ct = default);
    Task<ServiceResponse> GetAsync(Guid id, CancellationToken ct = default);
    Task<ServiceResponse> CreateAsync(SaveServiceRequest request, CancellationToken ct = default);
    Task<ServiceResponse> UpdateAsync(Guid id, SaveServiceRequest request, CancellationToken ct = default);
    Task DeactivateAsync(Guid id, CancellationToken ct = default);
}

public sealed class ServiceCatalogNotFoundException : Exception;
public sealed class ServiceCatalogConflictException(string message) : Exception(message);

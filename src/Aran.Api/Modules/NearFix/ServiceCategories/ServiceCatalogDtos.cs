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
    bool IsActive, DateTime CreatedAt, DateTime UpdatedAt);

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

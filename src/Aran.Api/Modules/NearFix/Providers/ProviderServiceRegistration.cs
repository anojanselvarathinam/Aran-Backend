using Aran.Api.Modules.NearFix.ServiceCategories;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderServiceRegistration
{
    public Guid ProviderId { get; set; }
    public Guid ServiceId { get; set; }
    public Provider Provider { get; set; } = null!;
    public ServiceCatalogEntry Service { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

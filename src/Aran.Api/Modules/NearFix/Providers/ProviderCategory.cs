using Aran.Api.Modules.NearFix.ServiceCategories;

namespace Aran.Api.Modules.NearFix.Providers;

public class ProviderCategory
{
    public Guid ProviderId { get; set; }

    public Guid CategoryId { get; set; }

    public Provider Provider { get; set; } = null!;

    public ServiceCategory ServiceCategory { get; set; } = null!;
}

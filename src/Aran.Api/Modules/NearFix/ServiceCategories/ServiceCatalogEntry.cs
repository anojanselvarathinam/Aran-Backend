namespace Aran.Api.Modules.NearFix.ServiceCategories;

// An individual service, distinct from the existing category taxonomy.
public sealed class ServiceCatalogEntry
{
    public Guid ServiceId { get; set; }
    public Guid CategoryId { get; set; }
    public ServiceCategory Category { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

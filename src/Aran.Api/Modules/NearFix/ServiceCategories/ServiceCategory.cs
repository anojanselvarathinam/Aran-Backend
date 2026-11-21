using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public class ServiceCategory
{
    [Key]
    public Guid CategoryId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

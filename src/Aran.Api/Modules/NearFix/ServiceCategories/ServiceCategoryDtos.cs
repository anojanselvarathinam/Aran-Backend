using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

public sealed class SaveServiceCategoryRequest
{
    [Required]
    [StringLength(150)]
    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }
}

public sealed class SetServiceCategoryStatusRequest
{
    [Required]
    public bool? IsActive { get; init; }
}

public sealed record ServiceCategoryResponse(
    Guid CategoryId,
    string Name,
    string? Description,
    bool IsActive,
    DateTime CreatedAt,
    DateTime UpdatedAt);

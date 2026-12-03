using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Shelters;

public class Shelter
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, MaxLength(200)] public required string Name { get; set; }
    [MaxLength(1000)] public string? Address { get; set; }
    [Range(-90, 90)] public double Latitude { get; set; }
    [Range(-180, 180)] public double Longitude { get; set; }
    [MaxLength(100)] public string? ContactName { get; set; }
    [MaxLength(30)] public string? ContactPhone { get; set; }
    [Range(0, 100000)] public int Capacity { get; set; }
    [Range(0, 100000)] public int AvailablePlaces { get; set; }
    public string FacilitiesJson { get; set; } = "[]";
    [Required, MaxLength(500)] public required string SourceAttribution { get; set; }
    public bool IsVerified { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public EvacuationGuidance? EvacuationGuidance { get; set; }
}

public class EvacuationGuidance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ShelterId { get; set; }
    public Shelter? Shelter { get; set; }
    [Required, MaxLength(5000)] public required string ContentEnglish { get; set; }
    [Required, MaxLength(5000)] public required string ContentSinhala { get; set; }
    [Required, MaxLength(5000)] public required string ContentTamil { get; set; }
    [Required, MaxLength(500)] public required string SourceAttribution { get; set; }
    public bool IsVerified { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

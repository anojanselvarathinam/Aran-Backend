using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Shelters;

public class ShelterDto
{
    [Required, StringLength(200)] public required string Name { get; init; }
    [StringLength(1000)] public string? Address { get; init; }
    [Range(-90, 90)] public double Latitude { get; init; }
    [Range(-180, 180)] public double Longitude { get; init; }
    [StringLength(100)] public string? ContactName { get; init; }
    [Phone, StringLength(30)] public string? ContactPhone { get; init; }
    [Range(0, 100000)] public int Capacity { get; init; }
    [Range(0, 100000)] public int AvailablePlaces { get; init; }
    public string[] Facilities { get; init; } = [];
    [Required, StringLength(500)] public required string SourceAttribution { get; init; }
    public bool IsVerified { get; init; }
}

public class EvacuationGuidanceDto
{
    [Required, StringLength(5000)] public required string ContentEnglish { get; init; }
    [Required, StringLength(5000)] public required string ContentSinhala { get; init; }
    [Required, StringLength(5000)] public required string ContentTamil { get; init; }
    [Required, StringLength(500)] public required string SourceAttribution { get; init; }
    public bool IsVerified { get; init; }
}

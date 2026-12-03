using System.Text.Json;

namespace Aran.Api.Modules.RescueLink.Shelters;

public record EvacuationGuidancePublicDto(
    Guid Id,
    Guid ShelterId,
    string ContentEnglish,
    string ContentSinhala,
    string ContentTamil,
    string SourceAttribution,
    DateTimeOffset UpdatedAt);

public record EvacuationGuidanceAdminDto(
    Guid Id,
    Guid ShelterId,
    string ContentEnglish,
    string ContentSinhala,
    string ContentTamil,
    string SourceAttribution,
    bool IsVerified,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Public shelter projection. Nested guidance is verified-only; no parent cycle.</summary>
public record ShelterPublicResponseDto(
    Guid Id,
    string Name,
    string? Address,
    double Latitude,
    double Longitude,
    string? ContactName,
    string? ContactPhone,
    int Capacity,
    int AvailablePlaces,
    string[] Facilities,
    string SourceAttribution,
    DateTimeOffset UpdatedAt,
    EvacuationGuidancePublicDto? EvacuationGuidance);

/// <summary>Admin shelter projection including verification flag.</summary>
public record ShelterAdminResponseDto(
    Guid Id,
    string Name,
    string? Address,
    double Latitude,
    double Longitude,
    string? ContactName,
    string? ContactPhone,
    int Capacity,
    int AvailablePlaces,
    string[] Facilities,
    string SourceAttribution,
    bool IsVerified,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    EvacuationGuidanceAdminDto? EvacuationGuidance);

/// <summary>Shelter summary embedded in guidance listings — omits contact details.</summary>
public record ShelterGuidanceSummaryDto(
    Guid Id,
    string Name,
    string? Address,
    double Latitude,
    double Longitude,
    int AvailablePlaces,
    string SourceAttribution);

public record EvacuationGuidanceListItemDto(
    Guid Id,
    Guid ShelterId,
    string ContentEnglish,
    string ContentSinhala,
    string ContentTamil,
    string SourceAttribution,
    DateTimeOffset UpdatedAt,
    ShelterGuidanceSummaryDto Shelter);

public record EvacuationGuidanceListResponseDto(
    string Disclaimer,
    IReadOnlyList<EvacuationGuidanceListItemDto> Guidance);

public static class ShelterResponseMapper
{
    public const string SafetyDisclaimer =
        "Guidance is informational and does not guarantee route or evacuation safety. Follow instructions from local authorities.";

    public static string[] ParseFacilities(string? facilitiesJson)
    {
        if (string.IsNullOrWhiteSpace(facilitiesJson)) return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(facilitiesJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static EvacuationGuidancePublicDto? ToPublicGuidance(EvacuationGuidance? g) =>
        g is { IsVerified: true }
            ? new(g.Id, g.ShelterId, g.ContentEnglish, g.ContentSinhala, g.ContentTamil, g.SourceAttribution, g.UpdatedAt)
            : null;

    public static EvacuationGuidanceAdminDto ToAdminGuidance(EvacuationGuidance g) =>
        new(g.Id, g.ShelterId, g.ContentEnglish, g.ContentSinhala, g.ContentTamil, g.SourceAttribution, g.IsVerified, g.CreatedAt, g.UpdatedAt);

    public static ShelterPublicResponseDto ToPublicDto(Shelter s) => new(
        s.Id,
        s.Name,
        s.Address,
        s.Latitude,
        s.Longitude,
        s.ContactName,
        s.ContactPhone,
        s.Capacity,
        s.AvailablePlaces,
        ParseFacilities(s.FacilitiesJson),
        s.SourceAttribution,
        s.UpdatedAt,
        ToPublicGuidance(s.EvacuationGuidance));

    public static ShelterAdminResponseDto ToAdminDto(Shelter s) => new(
        s.Id,
        s.Name,
        s.Address,
        s.Latitude,
        s.Longitude,
        s.ContactName,
        s.ContactPhone,
        s.Capacity,
        s.AvailablePlaces,
        ParseFacilities(s.FacilitiesJson),
        s.SourceAttribution,
        s.IsVerified,
        s.CreatedAt,
        s.UpdatedAt,
        s.EvacuationGuidance is null ? null : ToAdminGuidance(s.EvacuationGuidance));

    public static EvacuationGuidanceListItemDto ToListItem(EvacuationGuidance g)
    {
        var shelter = g.Shelter!;
        return new(
            g.Id,
            g.ShelterId,
            g.ContentEnglish,
            g.ContentSinhala,
            g.ContentTamil,
            g.SourceAttribution,
            g.UpdatedAt,
            new ShelterGuidanceSummaryDto(
                shelter.Id,
                shelter.Name,
                shelter.Address,
                shelter.Latitude,
                shelter.Longitude,
                shelter.AvailablePlaces,
                shelter.SourceAttribution));
    }
}

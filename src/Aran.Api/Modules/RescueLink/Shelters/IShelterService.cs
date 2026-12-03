using System.Text.Json;

namespace Aran.Api.Modules.RescueLink.Shelters;

public interface IShelterService
{
    string? ValidateShelter(ShelterDto dto);
    string? ValidateGuidance(EvacuationGuidanceDto dto);
    Shelter CreateEntity(ShelterDto dto, DateTimeOffset now);
    void ApplyUpdate(Shelter entity, ShelterDto dto, DateTimeOffset now);
    EvacuationGuidance CreateGuidance(Guid shelterId, EvacuationGuidanceDto dto, DateTimeOffset now);
    void ApplyGuidance(EvacuationGuidance entity, EvacuationGuidanceDto dto, DateTimeOffset now);
}

public sealed class ShelterService : IShelterService
{
    public string? ValidateShelter(ShelterDto dto)
    {
        if (dto.AvailablePlaces > dto.Capacity)
            return "Available places cannot exceed capacity.";
        if (HasPartialCoordinates(dto.Latitude, dto.Longitude))
            return "Latitude and longitude must both be provided as a coordinate pair.";
        return null;
    }

    public string? ValidateGuidance(EvacuationGuidanceDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.ContentEnglish) ||
            string.IsNullOrWhiteSpace(dto.ContentSinhala) ||
            string.IsNullOrWhiteSpace(dto.ContentTamil))
            return "Multilingual evacuation guidance content is required in English, Sinhala and Tamil.";
        if (string.IsNullOrWhiteSpace(dto.SourceAttribution))
            return "Source attribution is required.";
        return null;
    }

    public Shelter CreateEntity(ShelterDto dto, DateTimeOffset now) => new()
    {
        Name = dto.Name,
        Address = dto.Address,
        Latitude = dto.Latitude,
        Longitude = dto.Longitude,
        ContactName = dto.ContactName,
        ContactPhone = dto.ContactPhone,
        Capacity = dto.Capacity,
        AvailablePlaces = dto.AvailablePlaces,
        FacilitiesJson = JsonSerializer.Serialize(dto.Facilities ?? []),
        SourceAttribution = dto.SourceAttribution,
        IsVerified = dto.IsVerified,
        CreatedAt = now,
        UpdatedAt = now
    };

    public void ApplyUpdate(Shelter entity, ShelterDto dto, DateTimeOffset now)
    {
        entity.Name = dto.Name;
        entity.Address = dto.Address;
        entity.Latitude = dto.Latitude;
        entity.Longitude = dto.Longitude;
        entity.ContactName = dto.ContactName;
        entity.ContactPhone = dto.ContactPhone;
        entity.Capacity = dto.Capacity;
        entity.AvailablePlaces = dto.AvailablePlaces;
        entity.FacilitiesJson = JsonSerializer.Serialize(dto.Facilities ?? []);
        entity.SourceAttribution = dto.SourceAttribution;
        entity.IsVerified = dto.IsVerified;
        entity.UpdatedAt = now;
    }

    public EvacuationGuidance CreateGuidance(Guid shelterId, EvacuationGuidanceDto dto, DateTimeOffset now) => new()
    {
        ShelterId = shelterId,
        ContentEnglish = dto.ContentEnglish,
        ContentSinhala = dto.ContentSinhala,
        ContentTamil = dto.ContentTamil,
        SourceAttribution = dto.SourceAttribution,
        IsVerified = dto.IsVerified,
        CreatedAt = now,
        UpdatedAt = now
    };

    public void ApplyGuidance(EvacuationGuidance entity, EvacuationGuidanceDto dto, DateTimeOffset now)
    {
        entity.ContentEnglish = dto.ContentEnglish;
        entity.ContentSinhala = dto.ContentSinhala;
        entity.ContentTamil = dto.ContentTamil;
        entity.SourceAttribution = dto.SourceAttribution;
        entity.IsVerified = dto.IsVerified;
        entity.UpdatedAt = now;
    }

    // ShelterDto currently requires both doubles; reserved for future nullable coordinate contracts.
    private static bool HasPartialCoordinates(double latitude, double longitude) => false;
}

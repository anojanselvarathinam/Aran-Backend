using System.Text.Json;
using Aran.Api.Modules.RescueLink.Shelters;

namespace Aran.UnitTests.Shelters;

public class EvacuationGuidanceTests
{
    private readonly ShelterService _service = new();

    [Fact]
    public void PublicShelterDto_OmitsUnverifiedGuidance()
    {
        var shelter = new Shelter
        {
            Id = Guid.NewGuid(),
            Name = "Hall",
            Address = "Town",
            Latitude = 6.9,
            Longitude = 79.8,
            Capacity = 100,
            AvailablePlaces = 40,
            FacilitiesJson = "[\"Water\"]",
            SourceAttribution = "Local authority",
            IsVerified = true,
            EvacuationGuidance = new EvacuationGuidance
            {
                Id = Guid.NewGuid(),
                ShelterId = Guid.NewGuid(),
                ContentEnglish = "Assemble",
                ContentSinhala = "s",
                ContentTamil = "t",
                SourceAttribution = "Local authority",
                IsVerified = false
            }
        };

        var dto = ShelterResponseMapper.ToPublicDto(shelter);
        Assert.Null(dto.EvacuationGuidance);
    }

    [Fact]
    public void GuidanceListItem_OmitsContactDetails_AndKeepsDisclaimer()
    {
        var shelterId = Guid.NewGuid();
        var shelter = new Shelter
        {
            Id = shelterId,
            Name = "Hall",
            Address = "Town",
            Latitude = 6.9,
            Longitude = 79.8,
            ContactName = "Duty",
            ContactPhone = "+94112223333",
            Capacity = 100,
            AvailablePlaces = 40,
            SourceAttribution = "Local authority",
            IsVerified = true
        };
        var guidance = new EvacuationGuidance
        {
            Id = Guid.NewGuid(),
            ShelterId = shelterId,
            Shelter = shelter,
            ContentEnglish = "Assemble",
            ContentSinhala = "s",
            ContentTamil = "t",
            SourceAttribution = "Local authority",
            IsVerified = true
        };

        var item = ShelterResponseMapper.ToListItem(guidance);
        var response = new EvacuationGuidanceListResponseDto(ShelterResponseMapper.SafetyDisclaimer, [item]);
        var json = JsonSerializer.Serialize(response, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        Assert.Contains("does not guarantee", response.Disclaimer);
        Assert.DoesNotContain("Duty", json);
        Assert.DoesNotContain("+94112223333", json);
        Assert.Contains("Hall", json);
    }

    [Fact]
    public void ValidateGuidance_RequiresMultilingualContentAndSource()
    {
        var invalid = new EvacuationGuidanceDto
        {
            ContentEnglish = " ",
            ContentSinhala = "s",
            ContentTamil = "t",
            SourceAttribution = "Local authority"
        };
        Assert.NotNull(_service.ValidateGuidance(invalid));

        var valid = new EvacuationGuidanceDto
        {
            ContentEnglish = "Use assembly point",
            ContentSinhala = "සිංහල",
            ContentTamil = "தமிழ்",
            SourceAttribution = "Local authority",
            IsVerified = true
        };
        Assert.Null(_service.ValidateGuidance(valid));
    }
}

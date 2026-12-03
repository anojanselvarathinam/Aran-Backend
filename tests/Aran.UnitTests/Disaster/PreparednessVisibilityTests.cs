using Aran.Api.Modules.RescueLink.DisasterInformation;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using DisasterInfoEntity = Aran.Api.Modules.RescueLink.DisasterInformation.Models.DisasterInformation;

namespace Aran.UnitTests.Disaster;

public class PreparednessVisibilityTests
{
    private readonly DisasterInformationService _service = new();

    [Fact]
    public void ActivePublishedPreparedness_RequiresVerifiedPublishedParentAndGuidance()
    {
        var parentOk = new DisasterInfoEntity
        {
            Id = Guid.NewGuid(),
            TitleEnglish = "Flood",
            TitleSinhala = "s",
            TitleTamil = "t",
            ContentEnglish = "c",
            ContentSinhala = "c",
            ContentTamil = "c",
            Category = "Flood",
            SourceAttribution = "DMC",
            VerificationStatus = VerificationStatus.Verified,
            PublicationStatus = PublicationStatus.Published
        };
        var parentDraft = new DisasterInfoEntity
        {
            Id = Guid.NewGuid(),
            TitleEnglish = "Draft flood",
            TitleSinhala = "s",
            TitleTamil = "t",
            ContentEnglish = "c",
            ContentSinhala = "c",
            ContentTamil = "c",
            Category = "Flood",
            SourceAttribution = "DMC",
            VerificationStatus = VerificationStatus.Pending,
            PublicationStatus = PublicationStatus.Draft
        };

        var rows = new List<DisasterPreparednessGuidance>
        {
            new()
            {
                Id = Guid.NewGuid(),
                DisasterInformationId = parentOk.Id,
                DisasterInformation = parentOk,
                TitleEnglish = "Prep",
                TitleSinhala = "s",
                TitleTamil = "t",
                ContentEnglish = "c",
                ContentSinhala = "c",
                ContentTamil = "c",
                Category = "Flood",
                SourceAttribution = "DMC",
                VerificationStatus = VerificationStatus.Verified,
                PublicationStatus = PublicationStatus.Published
            },
            new()
            {
                Id = Guid.NewGuid(),
                DisasterInformationId = parentOk.Id,
                DisasterInformation = parentOk,
                TitleEnglish = "Draft prep",
                TitleSinhala = "s",
                TitleTamil = "t",
                ContentEnglish = "c",
                ContentSinhala = "c",
                ContentTamil = "c",
                Category = "Flood",
                SourceAttribution = "DMC",
                VerificationStatus = VerificationStatus.Pending,
                PublicationStatus = PublicationStatus.Draft
            },
            new()
            {
                Id = Guid.NewGuid(),
                DisasterInformationId = parentDraft.Id,
                DisasterInformation = parentDraft,
                TitleEnglish = "Orphaned visibility",
                TitleSinhala = "s",
                TitleTamil = "t",
                ContentEnglish = "c",
                ContentSinhala = "c",
                ContentTamil = "c",
                Category = "Flood",
                SourceAttribution = "DMC",
                VerificationStatus = VerificationStatus.Verified,
                PublicationStatus = PublicationStatus.Published
            }
        };

        var visible = _service.ActivePublishedPreparednessQuery(rows.AsQueryable()).ToList();
        Assert.Single(visible);
        Assert.Equal("Prep", visible[0].TitleEnglish);
    }
}

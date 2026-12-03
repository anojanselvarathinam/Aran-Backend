using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using DisasterInfoEntity = Aran.Api.Modules.RescueLink.DisasterInformation.Models.DisasterInformation;

namespace Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;

public record DisasterInformationResponseDto(
    Guid Id,
    string TitleEnglish,
    string TitleSinhala,
    string TitleTamil,
    string ContentEnglish,
    string ContentSinhala,
    string ContentTamil,
    string Category,
    string SourceAttribution,
    VerificationStatus VerificationStatus,
    PublicationStatus PublicationStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ExpiresAt);

public record PreparednessGuidanceResponseDto(
    Guid Id,
    Guid DisasterInformationId,
    string TitleEnglish,
    string TitleSinhala,
    string TitleTamil,
    string ContentEnglish,
    string ContentSinhala,
    string ContentTamil,
    string Category,
    string SourceAttribution,
    VerificationStatus VerificationStatus,
    PublicationStatus PublicationStatus,
    DateTimeOffset? ExpiresAt,
    DisasterInformationSummaryDto? Disaster);

public record DisasterInformationSummaryDto(
    Guid Id,
    string TitleEnglish,
    string TitleSinhala,
    string TitleTamil,
    string Category,
    string SourceAttribution,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ExpiresAt);

public static class DisasterResponseMapper
{
    public static DisasterInformationResponseDto ToDto(DisasterInfoEntity e) => new(
        e.Id,
        e.TitleEnglish,
        e.TitleSinhala,
        e.TitleTamil,
        e.ContentEnglish,
        e.ContentSinhala,
        e.ContentTamil,
        e.Category,
        e.SourceAttribution,
        e.VerificationStatus,
        e.PublicationStatus,
        e.CreatedAt,
        e.UpdatedAt,
        e.PublishedAt,
        e.ExpiresAt);

    public static PreparednessGuidanceResponseDto ToDto(DisasterPreparednessGuidance g) => new(
        g.Id,
        g.DisasterInformationId,
        g.TitleEnglish,
        g.TitleSinhala,
        g.TitleTamil,
        g.ContentEnglish,
        g.ContentSinhala,
        g.ContentTamil,
        g.Category,
        g.SourceAttribution,
        g.VerificationStatus,
        g.PublicationStatus,
        g.ExpiresAt,
        g.DisasterInformation is null ? null : new DisasterInformationSummaryDto(
            g.DisasterInformation.Id,
            g.DisasterInformation.TitleEnglish,
            g.DisasterInformation.TitleSinhala,
            g.DisasterInformation.TitleTamil,
            g.DisasterInformation.Category,
            g.DisasterInformation.SourceAttribution,
            g.DisasterInformation.PublishedAt,
            g.DisasterInformation.ExpiresAt));
}

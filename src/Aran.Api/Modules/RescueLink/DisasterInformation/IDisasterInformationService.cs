using Aran.Api.Modules.RescueLink.DisasterInformation.DTOs;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using DisasterInfoEntity = Aran.Api.Modules.RescueLink.DisasterInformation.Models.DisasterInformation;

namespace Aran.Api.Modules.RescueLink.DisasterInformation;

public interface IDisasterInformationService
{
    IQueryable<DisasterInfoEntity> ActivePublishedQuery(IQueryable<DisasterInfoEntity> source);
    IQueryable<DisasterPreparednessGuidance> ActivePublishedPreparednessQuery(IQueryable<DisasterPreparednessGuidance> source);
    string? ValidateExpiry(DateTimeOffset? expiresAt, DateTimeOffset now);
    string? ValidatePublish(VerificationStatus verification, PublicationStatus publication);
    DisasterInfoEntity CreateEntity(DisasterInformationCreateDto dto, DateTimeOffset now);
    void ApplyUpdate(DisasterInfoEntity entity, DisasterInformationUpdateDto dto, DateTimeOffset now);
    string? ApplyStatus(DisasterInfoEntity entity, DisasterInformationStatusDto dto, DateTimeOffset now);
}

public sealed class DisasterInformationService : IDisasterInformationService
{
    public IQueryable<DisasterInfoEntity> ActivePublishedQuery(IQueryable<DisasterInfoEntity> source) =>
        source.Where(x =>
            x.PublicationStatus == PublicationStatus.Published &&
            x.VerificationStatus == VerificationStatus.Verified &&
            (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow));

    public IQueryable<DisasterPreparednessGuidance> ActivePublishedPreparednessQuery(IQueryable<DisasterPreparednessGuidance> source) =>
        source.Where(x =>
            x.PublicationStatus == PublicationStatus.Published &&
            x.VerificationStatus == VerificationStatus.Verified &&
            (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) &&
            x.DisasterInformation != null &&
            x.DisasterInformation.PublicationStatus == PublicationStatus.Published &&
            x.DisasterInformation.VerificationStatus == VerificationStatus.Verified &&
            (x.DisasterInformation.ExpiresAt == null || x.DisasterInformation.ExpiresAt > DateTimeOffset.UtcNow));

    public string? ValidateExpiry(DateTimeOffset? expiresAt, DateTimeOffset now)
    {
        if (expiresAt is { } expiry && expiry <= now)
            return "ExpiresAt must be in the future when provided.";
        return null;
    }

    public string? ValidatePublish(VerificationStatus verification, PublicationStatus publication)
    {
        if (publication == PublicationStatus.Published && verification != VerificationStatus.Verified)
            return "Only verified content can be published.";
        return null;
    }

    public DisasterInfoEntity CreateEntity(DisasterInformationCreateDto dto, DateTimeOffset now) => new()
    {
        TitleEnglish = dto.TitleEnglish,
        TitleSinhala = dto.TitleSinhala,
        TitleTamil = dto.TitleTamil,
        ContentEnglish = dto.ContentEnglish,
        ContentSinhala = dto.ContentSinhala,
        ContentTamil = dto.ContentTamil,
        Category = dto.Category,
        SourceAttribution = dto.SourceAttribution,
        ExpiresAt = dto.ExpiresAt,
        VerificationStatus = VerificationStatus.Pending,
        PublicationStatus = PublicationStatus.Draft,
        CreatedAt = now,
        UpdatedAt = now
    };

    public void ApplyUpdate(DisasterInfoEntity entity, DisasterInformationUpdateDto dto, DateTimeOffset now)
    {
        entity.TitleEnglish = dto.TitleEnglish;
        entity.TitleSinhala = dto.TitleSinhala;
        entity.TitleTamil = dto.TitleTamil;
        entity.ContentEnglish = dto.ContentEnglish;
        entity.ContentSinhala = dto.ContentSinhala;
        entity.ContentTamil = dto.ContentTamil;
        entity.Category = dto.Category;
        entity.SourceAttribution = dto.SourceAttribution;
        entity.ExpiresAt = dto.ExpiresAt;
        entity.UpdatedAt = now;
    }

    public string? ApplyStatus(DisasterInfoEntity entity, DisasterInformationStatusDto dto, DateTimeOffset now)
    {
        var publishError = ValidatePublish(dto.VerificationStatus, dto.PublicationStatus);
        if (publishError is not null) return publishError;

        entity.VerificationStatus = dto.VerificationStatus;
        entity.PublicationStatus = dto.PublicationStatus;
        entity.UpdatedAt = now;

        if (dto.PublicationStatus == PublicationStatus.Published)
            entity.PublishedAt ??= now;

        // Scheduled remains a stored state only; no scheduler is implemented in this scope.
        // Archived retains PublishedAt for audit of prior publication.
        return null;
    }
}

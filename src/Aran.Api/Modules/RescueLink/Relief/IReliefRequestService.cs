using Aran.Api.Modules.RescueLink.Common;

namespace Aran.Api.Modules.RescueLink.Relief;

public interface IReliefRequestService
{
    /// <summary>Canonical category vocabulary for coordination with inventory. Case-insensitive match.</summary>
    static IReadOnlySet<string> SupportedCategories { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Food",
        "Drinking Water",
        "Water",
        "Medical Supplies",
        "Temporary Shelter Supplies",
        "Clothing",
        "Baby Supplies",
        "Hygiene Supplies",
        "Other"
    };

    string? ValidateSubmission(ReliefRequestCreateDto dto);
    ReliefRequest CreateRequest(ReliefRequestCreateDto dto, string? ownerId, Guid? ownerGuestId, DateTimeOffset now);
    string? ApplyCorrection(ReliefRequest entity, ReliefRequestCorrectionDto dto, string? actorId, Guid? actorGuestId, DateTimeOffset now);
}

public sealed class ReliefRequestService : IReliefRequestService
{
    public string? ValidateSubmission(ReliefRequestCreateDto dto)
    {
        if (dto.Items is null || dto.Items.Count == 0)
            return "At least one relief item is required.";
        if (dto.Items.Count > 50)
            return "A request may include at most 50 items.";

        if (RescueLinkQueryRules.HasPartialCoordinates(dto.Latitude, dto.Longitude))
            return "Latitude and longitude must both be provided as a coordinate pair.";

        foreach (var item in dto.Items)
        {
            if (!IReliefRequestService.SupportedCategories.Contains(item.Category))
                return $"Unsupported relief category '{item.Category}'. Use an approved category or Other.";
            if (item.Quantity < 1)
                return "Item quantity must be at least 1.";
        }

        return null;
    }

    public ReliefRequest CreateRequest(ReliefRequestCreateDto dto, string? ownerId, Guid? ownerGuestId, DateTimeOffset now)
    {
        if ((ownerId is null) == (ownerGuestId is null))
            throw new ArgumentException("Exactly one Relief request owner is required.");

        var ownerKey = ownerId ?? ownerGuestId!.Value.ToString("D");
        var e = new ReliefRequest
        {
            OwnerId = ownerId,
            OwnerGuestId = ownerGuestId,
            AffectedPersonCount = dto.AffectedPersonCount,
            Urgency = dto.Urgency,
            LocationDescription = dto.LocationDescription,
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            Status = ReliefRequestStatus.Submitted,
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var i in dto.Items)
            e.Items.Add(new ReliefRequestItem
            {
                Category = i.Category,
                ItemName = i.ItemName,
                Unit = i.Unit,
                Quantity = i.Quantity
            });

        e.StatusHistory.Add(new ReliefRequestStatusHistory
        {
            NewStatus = ReliefRequestStatus.Submitted,
            ChangedBy = ownerKey,
            Note = "Request submitted",
            ChangedAt = now
        });

        return e;
    }

    public string? ApplyCorrection(ReliefRequest entity, ReliefRequestCorrectionDto dto, string? actorId, Guid? actorGuestId, DateTimeOffset now)
    {
        var isOwner =
            (actorId is not null && entity.OwnerId == actorId && entity.OwnerGuestId is null) ||
            (actorGuestId is not null && entity.OwnerGuestId == actorGuestId && entity.OwnerId is null);
        if (!isOwner)
            return "forbidden";
        if (entity.Status is not (ReliefRequestStatus.Submitted or ReliefRequestStatus.UnderReview))
            return "conflict";
        if (ValidateSubmission(dto) is { } validationError)
            return validationError;

        entity.AffectedPersonCount = dto.AffectedPersonCount;
        entity.Urgency = dto.Urgency;
        entity.LocationDescription = dto.LocationDescription;
        entity.Latitude = dto.Latitude;
        entity.Longitude = dto.Longitude;
        entity.UpdatedAt = now;
        return null;
    }
}

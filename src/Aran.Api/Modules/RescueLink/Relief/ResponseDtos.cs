namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>Line-item projection without parent navigation.</summary>
public record ReliefRequestItemResponseDto(
    Guid Id,
    string Category,
    string ItemName,
    string Unit,
    decimal Quantity);

/// <summary>Owner-safe status history: no actor identifiers or internal notes.</summary>
public record ReliefStatusHistoryUserResponseDto(
    Guid Id,
    ReliefRequestStatus? PreviousStatus,
    ReliefRequestStatus NewStatus,
    DateTimeOffset ChangedAt);

/// <summary>Admin status history including actor and note.</summary>
public record ReliefStatusHistoryAdminResponseDto(
    Guid Id,
    ReliefRequestStatus? PreviousStatus,
    ReliefRequestStatus NewStatus,
    string ChangedBy,
    string? Note,
    DateTimeOffset ChangedAt);

/// <summary>Owner-facing relief request; omits AdminNotes and internal history fields.</summary>
public record ReliefRequestUserResponseDto(
    Guid Id,
    string? OwnerId,
    int AffectedPersonCount,
    ReliefUrgency Urgency,
    string LocationDescription,
    double? Latitude,
    double? Longitude,
    ReliefRequestStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ReliefRequestItemResponseDto> Items,
    IReadOnlyList<ReliefStatusHistoryUserResponseDto> StatusHistory);

/// <summary>Admin-facing relief request including review notes and full history.</summary>
public record ReliefRequestAdminResponseDto(
    Guid Id,
    string? OwnerId,
    int AffectedPersonCount,
    ReliefUrgency Urgency,
    string LocationDescription,
    double? Latitude,
    double? Longitude,
    ReliefRequestStatus Status,
    string? AdminNotes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ReliefRequestItemResponseDto> Items,
    IReadOnlyList<ReliefStatusHistoryAdminResponseDto> StatusHistory);

public static class ReliefResponseMapper
{
    public static ReliefRequestItemResponseDto ToItemDto(ReliefRequestItem item) =>
        new(item.Id, item.Category, item.ItemName, item.Unit, item.Quantity);

    public static ReliefStatusHistoryUserResponseDto ToUserHistoryDto(ReliefRequestStatusHistory h) =>
        new(h.Id, h.PreviousStatus, h.NewStatus, h.ChangedAt);

    public static ReliefStatusHistoryAdminResponseDto ToAdminHistoryDto(ReliefRequestStatusHistory h) =>
        new(h.Id, h.PreviousStatus, h.NewStatus, h.ChangedBy, h.Note, h.ChangedAt);

    public static ReliefRequestUserResponseDto ToUserDto(ReliefRequest e) => new(
        e.Id,
        e.OwnerId,
        e.AffectedPersonCount,
        e.Urgency,
        e.LocationDescription,
        e.Latitude,
        e.Longitude,
        e.Status,
        e.CreatedAt,
        e.UpdatedAt,
        e.Items.Select(ToItemDto).ToList(),
        e.StatusHistory.OrderBy(h => h.ChangedAt).Select(ToUserHistoryDto).ToList());

    public static ReliefRequestAdminResponseDto ToAdminDto(ReliefRequest e) => new(
        e.Id,
        e.OwnerId,
        e.AffectedPersonCount,
        e.Urgency,
        e.LocationDescription,
        e.Latitude,
        e.Longitude,
        e.Status,
        e.AdminNotes,
        e.CreatedAt,
        e.UpdatedAt,
        e.Items.Select(ToItemDto).ToList(),
        e.StatusHistory.OrderBy(h => h.ChangedAt).Select(ToAdminHistoryDto).ToList());
}

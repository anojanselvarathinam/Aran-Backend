using System.ComponentModel.DataAnnotations;

namespace Aran.Api.Modules.RescueLink.Volunteers;

public sealed class VolunteerPresenceRequest
{
    [Required]
    public bool? IsOnline { get; set; }

    [Range(-90, 90)]
    public double? Latitude { get; set; }

    [Range(-180, 180)]
    public double? Longitude { get; set; }
}

public sealed record VolunteerPresenceResponse(
    bool IsOnline, double? Latitude, double? Longitude, DateTime? OnlineSinceUtc, DateTime? LastSeenAtUtc);

public sealed class VolunteerLocationRequest
{
    [Required, Range(-90, 90)]
    public double? Latitude { get; set; }

    [Required, Range(-180, 180)]
    public double? Longitude { get; set; }
}

public sealed class VolunteerDeliverRequest
{
    /// <summary>The recipient's 6-digit delivery code.</summary>
    [Required, RegularExpression("^[0-9]{6}$")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Optional delivered quantities per item. Omitted items are delivered in full.</summary>
    public List<VolunteerDeliveredItem>? Items { get; set; }

    /// <summary>Client-generated id so offline retries are idempotent.</summary>
    [StringLength(128)]
    public string? ClientRequestId { get; set; }
}

public sealed class VolunteerDeliveredItem
{
    [Required]
    public Guid? DeliveryItemId { get; set; }

    [Range(typeof(decimal), "0", "1000000")]
    public decimal Quantity { get; set; }
}

public sealed record VolunteerTaskPoint(
    string Area, double? Latitude, double? Longitude, bool IsApproximate,
    string? Address, string? ContactName, string? ContactPhone);

public sealed record VolunteerTaskItem(
    Guid DeliveryItemId, string Name, string Category, string Unit,
    decimal PlannedQuantity, decimal PickedUpQuantity, decimal DeliveredQuantity);

public sealed record VolunteerTaskResponse(
    Guid TaskId,
    string TaskCode,
    string Stage,
    string DeliveryType,
    string Urgency,
    bool IsUrgent,
    bool IsAssignedToMe,
    DateTime CreatedAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? CompleteByUtc,
    DateTime? PickupArrivedAtUtc,
    DateTime? PickedUpAtUtc,
    DateTime? DestinationArrivedAtUtc,
    DateTime? CompletedAtUtc,
    double? DistanceFromMeKm,
    double? RouteKm,
    VolunteerTaskPoint Pickup,
    VolunteerTaskPoint Dropoff,
    IReadOnlyList<VolunteerTaskItem> Items,
    string? CancellationReason);

public sealed record VolunteerMyTasksResponse(
    IReadOnlyList<VolunteerTaskResponse> Active,
    IReadOnlyList<VolunteerTaskResponse> Completed,
    IReadOnlyList<VolunteerTaskResponse> Cancelled);

public sealed record ReliefNeedItem(string Category, string ItemName, string Unit, decimal Quantity);

public sealed record ReliefNeedResponse(
    Guid ReliefRequestId, string Area, string Urgency, int AffectedPersonCount,
    DateTimeOffset CreatedAt, IReadOnlyList<ReliefNeedItem> Items);

public sealed record RecipientDeliveryCodeResponse(Guid DeliveryId, string Code, DateTime ExpiresAtUtc);

public sealed record RecipientDeliveryStatusResponse(
    Guid DeliveryId, string Stage, string? VolunteerFirstName,
    DateTime? PickedUpAtUtc, DateTime? DestinationArrivedAtUtc, DateTime? CompletedAtUtc,
    IReadOnlyList<VolunteerTaskItem> Items);

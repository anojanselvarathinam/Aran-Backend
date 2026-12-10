namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>Online/offline state and last known location of an approved volunteer.</summary>
public sealed class VolunteerPresence
{
    public Guid UserId { get; set; }
    public bool IsOnline { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime? OnlineSinceUtc { get; set; }
    public DateTime LastSeenAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

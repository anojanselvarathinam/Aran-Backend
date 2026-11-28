namespace Aran.Api.Modules.NearFix.Providers;

public enum ProviderVerificationStatus
{
    Pending,
    Verified,
    Rejected
}

public class Provider
{
    public Guid ProviderId { get; set; }

    // The Users module does not exist yet, so this required unique identifier
    // intentionally has no foreign key until that module defines its key.
    public Guid UserId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string? Description { get; set; }

    public int ExperienceYears { get; set; }

    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    public int? ServiceRadiusKm { get; set; }

    public ProviderVerificationStatus VerificationStatus { get; set; } = ProviderVerificationStatus.Pending;

    public bool IsAvailable { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime? OfflineSinceUtc { get; set; }
    public Guid? InactivityCycleId { get; set; }
    // Null on legacy deactivations: never assume those are safe to reactivate.
    public string? DeactivationReason { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<ProviderCategory> Categories { get; set; } = new List<ProviderCategory>();
}

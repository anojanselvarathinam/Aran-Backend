namespace Aran.Api.Infrastructure.Persistence.Entities;

public sealed class GuestAccount
{
    public Guid GuestId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string? AgreementVersion { get; set; }
    public DateTime? AgreementAcceptedAtUtc { get; set; }
    public int UsedRequests { get; set; }
    public long Version { get; set; }
    public Guid? ConvertedUserId { get; set; }
    public DateTime? ConvertedAtUtc { get; set; }
}

public sealed class GuestSession
{
    public Guid SessionId { get; set; }
    public Guid GuestId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
}

public sealed class GuestRequestUsage
{
    public Guid UsageId { get; set; }
    public Guid GuestId { get; set; }
    public required string IdempotencyKey { get; set; }
    public required string RequestHash { get; set; }
    public required string Feature { get; set; }
    public required string AcceptedReference { get; set; }
    public bool CountsTowardQuota { get; set; }
    public DateTime AcceptedAtUtc { get; set; }
}

public sealed class GuestLocation
{
    public Guid LocationId { get; set; }
    public Guid GuestId { get; set; }
    public Guid RequestReference { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double AccuracyMeters { get; set; }
    public DateTime CapturedAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
}

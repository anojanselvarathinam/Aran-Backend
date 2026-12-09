using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs;

public sealed record GuestUsageResponse(int Used, int Remaining, bool RegistrationRequired);
public sealed record GuestSessionResponse(Guid GuestId, string SessionToken, string TokenType, DateTime ExpiresAtUtc, GuestUsageResponse Usage);
public sealed record GuestMeResponse(Guid GuestId, DateTime ExpiresAtUtc, GuestUsageResponse Usage);
public sealed record GuestLocationResponse(Guid LocationId, Guid RequestReference, DateTime ReceivedAtUtc);
public sealed record GuestConversionResponse(Guid GuestId, Guid UserId);

public sealed class GuestCreateRequest
{
    [Required] public bool AgreementAccepted { get; init; }
    [Required, StringLength(32)] public string AgreementVersion { get; init; } = "";
}

public sealed class GuestConvertRequest
{
    [Required, StringLength(128)] public string GuestToken { get; init; } = "";
}

public sealed class GuestLocationRequest
{
    // Correlates one foreground request; never used as an ownership credential.
    public Guid RequestReference { get; init; }
    [Required, Range(-90d, 90d)] public double? Latitude { get; init; }
    [Required, Range(-180d, 180d)] public double? Longitude { get; init; }
    [Required, Range(0d, 100000d)] public double? AccuracyMeters { get; init; }
    [Required] public DateTimeOffset? CapturedAt { get; init; }
}

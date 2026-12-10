namespace Aran.Api.Infrastructure.Persistence.Entities;

public sealed class RegistrationOtpChallenge
{
    public Guid UserId { get; set; }
    public required byte[] OtpHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public User User { get; set; } = null!;
}

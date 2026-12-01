namespace Aran.Api.Infrastructure.Persistence.Entities;

public sealed class AdminSession
{
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastActivityAtUtc { get; set; }
    public DateTime AbsoluteExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? RevocationReason { get; set; }
    public User User { get; set; } = null!;
    public ICollection<AdminSessionRefreshToken> RefreshTokens { get; set; } = new List<AdminSessionRefreshToken>();
}

public sealed class AdminSessionRefreshToken
{
    public Guid RefreshTokenId { get; set; }
    public Guid SessionId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
    public AdminSession Session { get; set; } = null!;
}

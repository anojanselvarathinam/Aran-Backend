namespace Aran.Api.Infrastructure.Persistence.Entities;

public class UserProfile
{
    public Guid UserId { get; set; }
    public required string DisplayName { get; set; }
    public string? ProfileImageUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public User User { get; set; } = null!;
}

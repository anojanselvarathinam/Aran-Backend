namespace Aran.Api.Infrastructure.Persistence.Entities;

public class UserCredential
{
    public Guid UserId { get; set; }
    public required string PasswordHash { get; set; }
    public DateTimeOffset? PasswordChangedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User User { get; set; } = null!;
}

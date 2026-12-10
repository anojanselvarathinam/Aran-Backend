namespace Aran.Api.Infrastructure.Persistence.Entities;

public class User
{
    public Guid UserId { get; set; }
    public required string LoginIdentifier { get; set; }
    public required string NormalizedLoginIdentifier { get; set; }
    public string? Username { get; set; }
    public string? NormalizedUsername { get; set; }
    public required string AccountStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    public UserCredential? Credential { get; set; }
    public UserProfile? Profile { get; set; }
    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
}

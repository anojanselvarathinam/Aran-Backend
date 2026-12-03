namespace Aran.Api.Infrastructure.Persistence.Entities;

public class Role
{
    public Guid RoleId { get; set; }
    public required string RoleCode { get; set; }
    public required string Scope { get; set; }
    public string? Description { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
}

namespace Aran.Api.Infrastructure.Persistence.Entities;

public enum RoleApplicationStatus { Pending, Approved, Rejected, Withdrawn }

public sealed class RoleApplication
{
    public Guid ApplicationId { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public required string Reason { get; set; }
    public string? Specialization { get; set; }
    public int? ExperienceYears { get; set; }
    public string? ServiceArea { get; set; }
    public string? ProfessionalDescription { get; set; }
    public RoleApplicationStatus Status { get; set; }
    public Guid? ReviewedBy { get; set; }
    public string? ReviewNotes { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Role Role { get; set; } = null!;
}

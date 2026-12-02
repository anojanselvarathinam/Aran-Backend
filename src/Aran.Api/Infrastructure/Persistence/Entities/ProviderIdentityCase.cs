namespace Aran.Api.Infrastructure.Persistence.Entities;

public enum ProviderIdentityStatus { Draft, Submitted, CorrectionRequired, Approved, Rejected }

public sealed class ProviderIdentityCase
{
    public Guid ApplicationId { get; set; }
    public Guid UserId { get; set; }
    public string? FrontStorageKey { get; set; }
    public string? BackStorageKey { get; set; }
    public string? FrontSha256 { get; set; }
    public string? BackSha256 { get; set; }
    public string? FrontContentType { get; set; }
    public string? BackContentType { get; set; }
    public DateTime? FrontUploadedAtUtc { get; set; }
    public DateTime? BackUploadedAtUtc { get; set; }
    public ProviderIdentityStatus Status { get; set; } = ProviderIdentityStatus.Draft;
    public Guid? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewReason { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public long Version { get; set; }
}

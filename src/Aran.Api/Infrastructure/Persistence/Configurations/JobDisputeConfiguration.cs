using Aran.Api.Modules.NearFix.Bookings.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class JobIssueConfiguration : IEntityTypeConfiguration<JobIssue>
{
    public void Configure(EntityTypeBuilder<JobIssue> b)
    {
        b.ToTable("job_issues", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_job_issues_category", "category IN ('ProviderLeft','WorkIncomplete','ProviderNotResponding','Other')");
            t.HasCheckConstraint("ck_job_issues_description", "length(trim(description)) BETWEEN 3 AND 2000");
        });
        b.HasKey(x => x.IssueId);
        b.Property(x => x.IssueId).HasColumnName("issue_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Category).HasColumnName("category").HasMaxLength(32).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000).IsRequired();
        b.Property(x => x.ReportedByUserId).HasColumnName("reported_by_user_id");
        b.Property(x => x.ReportedAtUtc).HasColumnName("reported_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.JobId, x.ReportedAtUtc, x.IssueId });
    }
}

public sealed class JobResolutionConfiguration : IEntityTypeConfiguration<JobResolution>
{
    public void Configure(EntityTypeBuilder<JobResolution> b)
    {
        b.ToTable("job_resolutions", "nearfix", t =>
        {
            t.HasCheckConstraint("ck_job_resolutions_outcome", "outcome IN ('ResumeWork','VerifiedCompletion','TerminateIncomplete','ContinueInvestigation')");
            t.HasCheckConstraint("ck_job_resolutions_reason", "length(trim(reason)) BETWEEN 3 AND 2000");
            t.HasCheckConstraint("ck_job_resolutions_evidence", "(outcome <> 'VerifiedCompletion' AND (evidence_summary IS NULL OR length(trim(evidence_summary)) BETWEEN 3 AND 2000)) OR (outcome = 'VerifiedCompletion' AND evidence_summary IS NOT NULL AND length(trim(evidence_summary)) BETWEEN 3 AND 2000)");
        });
        b.HasKey(x => x.ResolutionId);
        b.Property(x => x.ResolutionId).HasColumnName("resolution_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(32).IsRequired();
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(2000).IsRequired();
        b.Property(x => x.EvidenceSummary).HasColumnName("evidence_summary").HasMaxLength(2000);
        b.Property(x => x.AdminUserId).HasColumnName("admin_user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.JobId, x.CreatedAtUtc, x.ResolutionId });
    }
}

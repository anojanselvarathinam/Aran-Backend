using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RequestScreeningResultConfiguration : IEntityTypeConfiguration<RequestScreeningResult>
{
    public void Configure(EntityTypeBuilder<RequestScreeningResult> b)
    {
        b.ToTable("RequestScreeningResults", t =>
        {
            t.HasCheckConstraint("CK_RequestScreeningResults_RequestType", "\"RequestType\" BETWEEN 0 AND 1");
            t.HasCheckConstraint("CK_RequestScreeningResults_Outcome", "\"Outcome\" BETWEEN 0 AND 2");
            t.HasCheckConstraint("CK_RequestScreeningResults_ReviewStatus", "\"ReviewStatus\" BETWEEN 0 AND 2");
            t.HasCheckConstraint("CK_RequestScreeningResults_ReviewedAt", "\"ReviewedAtUtc\" IS NULL OR \"ReviewedAtUtc\" >= \"AnalyzedAtUtc\"");
        });
        b.HasKey(x => x.Id).HasName("PK_RequestScreeningResults");
        b.Property(x => x.Id).HasColumnName(nameof(RequestScreeningResult.Id)).HasColumnType("uuid");
        b.Property(x => x.RequestId).HasColumnName(nameof(RequestScreeningResult.RequestId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.RequestType).HasColumnName(nameof(RequestScreeningResult.RequestType)).HasConversion<int>().IsRequired();
        b.Property(x => x.Outcome).HasColumnName(nameof(RequestScreeningResult.Outcome)).HasConversion<int>().IsRequired();
        b.Property(x => x.ReviewStatus).HasColumnName(nameof(RequestScreeningResult.ReviewStatus)).HasConversion<int>().IsRequired().IsConcurrencyToken();
        b.Property(x => x.RuleSetVersion).HasColumnName(nameof(RequestScreeningResult.RuleSetVersion)).HasMaxLength(64).IsRequired();
        b.Property(x => x.AnalyzedByActorUserId).HasColumnName(nameof(RequestScreeningResult.AnalyzedByActorUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.AnalyzedAtUtc).HasColumnName(nameof(RequestScreeningResult.AnalyzedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.Property(x => x.ReviewedAtUtc).HasColumnName(nameof(RequestScreeningResult.ReviewedAtUtc)).HasColumnType("timestamp with time zone");
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AnalyzedByActorUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_RequestScreeningResults_Users_AnalyzedByActorUserId");
        b.HasMany(x => x.Flags).WithOne().HasForeignKey(x => x.ScreeningResultId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_RequestScreeningFlags_RequestScreeningResults_ScreeningResultId");
        b.HasMany(x => x.Reviews).WithOne().HasForeignKey(x => x.ScreeningResultId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_RequestScreeningReviews_RequestScreeningResults_ScreeningResultId");
        b.HasIndex(x => new { x.RequestId, x.RequestType, x.AnalyzedAtUtc }).HasDatabaseName("IX_RequestScreeningResults_Request_Type_AnalyzedAtUtc");
        b.HasIndex(x => new { x.ReviewStatus, x.Outcome, x.AnalyzedAtUtc }).HasFilter("\"ReviewStatus\" = 1").HasDatabaseName("IX_RequestScreeningResults_PendingReview");
    }
}

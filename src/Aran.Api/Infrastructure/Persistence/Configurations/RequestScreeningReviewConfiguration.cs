using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RequestScreeningReviewConfiguration : IEntityTypeConfiguration<RequestScreeningReview>
{
    public void Configure(EntityTypeBuilder<RequestScreeningReview> b)
    {
        b.ToTable("RequestScreeningReviews", t => t.HasCheckConstraint("CK_RequestScreeningReviews_Decision", "\"Decision\" BETWEEN 0 AND 2"));
        b.HasKey(x => x.Id).HasName("PK_RequestScreeningReviews");
        b.Property(x => x.Id).HasColumnName(nameof(RequestScreeningReview.Id)).HasColumnType("uuid");
        b.Property(x => x.ScreeningResultId).HasColumnName(nameof(RequestScreeningReview.ScreeningResultId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.ReviewerUserId).HasColumnName(nameof(RequestScreeningReview.ReviewerUserId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Decision).HasColumnName(nameof(RequestScreeningReview.Decision)).HasConversion<int>().IsRequired();
        b.Property(x => x.ReviewReason).HasColumnName(nameof(RequestScreeningReview.ReviewReason)).HasMaxLength(1000).IsRequired();
        b.Property(x => x.ReviewedAtUtc).HasColumnName(nameof(RequestScreeningReview.ReviewedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewerUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_RequestScreeningReviews_Users_ReviewerUserId");
        b.HasIndex(x => new { x.ScreeningResultId, x.ReviewedAtUtc }).HasDatabaseName("IX_RequestScreeningReviews_Result_ReviewedAtUtc");
    }
}

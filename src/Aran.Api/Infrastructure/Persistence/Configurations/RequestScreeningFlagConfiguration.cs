using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class RequestScreeningFlagConfiguration : IEntityTypeConfiguration<RequestScreeningFlag>
{
    public void Configure(EntityTypeBuilder<RequestScreeningFlag> b)
    {
        b.ToTable("RequestScreeningFlags", t =>
        {
            t.HasCheckConstraint("CK_RequestScreeningFlags_Type", "\"Type\" BETWEEN 0 AND 3");
            t.HasCheckConstraint("CK_RequestScreeningFlags_Severity", "\"Severity\" BETWEEN 0 AND 2");
        });
        b.HasKey(x => x.Id).HasName("PK_RequestScreeningFlags");
        b.Property(x => x.Id).HasColumnName(nameof(RequestScreeningFlag.Id)).HasColumnType("uuid");
        b.Property(x => x.ScreeningResultId).HasColumnName(nameof(RequestScreeningFlag.ScreeningResultId)).HasColumnType("uuid").IsRequired();
        b.Property(x => x.Type).HasColumnName(nameof(RequestScreeningFlag.Type)).HasConversion<int>().IsRequired();
        b.Property(x => x.Severity).HasColumnName(nameof(RequestScreeningFlag.Severity)).HasConversion<int>().IsRequired();
        b.Property(x => x.Explanation).HasColumnName(nameof(RequestScreeningFlag.Explanation)).HasMaxLength(500).IsRequired();
        b.Property(x => x.RelatedRequestId).HasColumnName(nameof(RequestScreeningFlag.RelatedRequestId)).HasColumnType("uuid");
        b.Property(x => x.DetectedAtUtc).HasColumnName(nameof(RequestScreeningFlag.DetectedAtUtc)).HasColumnType("timestamp with time zone").IsRequired();
        b.HasIndex(x => new { x.ScreeningResultId, x.Type }).HasDatabaseName("IX_RequestScreeningFlags_Result_Type");
        b.HasIndex(x => x.RelatedRequestId).HasDatabaseName("IX_RequestScreeningFlags_RelatedRequestId");
    }
}

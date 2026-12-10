using Aran.Api.Modules.NearFix.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aran.Api.Infrastructure.Persistence.Configurations;

public sealed class ProviderScheduleConfiguration : IEntityTypeConfiguration<ProviderSchedule>
{
    public void Configure(EntityTypeBuilder<ProviderSchedule> b)
    {
        b.ToTable("provider_schedules", "nearfix", t => {
            t.HasCheckConstraint("ck_schedule_days", "working_days_mask BETWEEN 1 AND 127");
            t.HasCheckConstraint("ck_schedule_hours", "start_time < end_time");
            t.HasCheckConstraint("ck_schedule_vacation", "(vacation_start IS NULL AND vacation_end IS NULL) OR (vacation_start IS NOT NULL AND vacation_end IS NOT NULL AND vacation_start <= vacation_end)");
            t.HasCheckConstraint("ck_schedule_version", "version > 0");
        });
        b.HasKey(x => x.ProviderId);
        b.Property(x => x.ProviderId).HasColumnName("provider_id");
        b.Property(x => x.WorkingDaysMask).HasColumnName("working_days_mask");
        b.Property(x => x.StartTime).HasColumnName("start_time");
        b.Property(x => x.EndTime).HasColumnName("end_time");
        b.Property(x => x.TimeZone).HasColumnName("time_zone").HasMaxLength(100).IsRequired();
        b.Property(x => x.VacationEnabled).HasColumnName("vacation_enabled");
        b.Property(x => x.VacationStart).HasColumnName("vacation_start");
        b.Property(x => x.VacationEnd).HasColumnName("vacation_end");
        b.Property(x => x.EmergencyPause).HasColumnName("emergency_pause");
        b.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        b.HasOne<Provider>().WithOne().HasForeignKey<ProviderSchedule>(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
    }
}

using System.ComponentModel.DataAnnotations;
using Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderScheduleTests
{
    private static ProviderSchedule Schedule() => new() {
        WorkingDaysMask = 1, StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(17, 0),
        TimeZone = "Asia/Colombo", Version = 1
    };

    [Fact]
    public void UsesLocalDayAndHalfOpenWorkingHours()
    {
        var schedule = Schedule();
        Assert.True(ProviderScheduleService.IsAvailable(schedule, new DateTimeOffset(2026, 12, 7, 3, 30, 0, TimeSpan.Zero)));
        Assert.False(ProviderScheduleService.IsAvailable(schedule, new DateTimeOffset(2026, 12, 7, 11, 30, 0, TimeSpan.Zero)));
        Assert.False(ProviderScheduleService.IsAvailable(schedule, new DateTimeOffset(2026, 12, 8, 4, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void PauseAndVacationRestrictAvailability()
    {
        var schedule = Schedule();
        var now = new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero);
        schedule.EmergencyPause = true;
        Assert.False(ProviderScheduleService.IsAvailable(schedule, now));
        schedule.EmergencyPause = false; schedule.VacationEnabled = true;
        Assert.False(ProviderScheduleService.IsAvailable(schedule, now));
        schedule.VacationStart = new DateOnly(2026, 12, 8); schedule.VacationEnd = new DateOnly(2026, 12, 9);
        Assert.True(ProviderScheduleService.IsAvailable(schedule, now));
        schedule.VacationStart = new DateOnly(2026, 12, 7);
        Assert.False(ProviderScheduleService.IsAvailable(schedule, now));
    }

    [Fact]
    public void RejectsInvalidDatesAndUnknownZones()
    {
        Assert.Throws<ValidationException>(() => ProviderScheduleService.Validate(new(1, new(9, 0), new(17, 0),
            "Asia/Colombo", true, new DateOnly(2026, 12, 1), null, false, 0)));
        Assert.Throws<ValidationException>(() => ProviderScheduleService.Validate(new(1, new(9, 0), new(17, 0),
            "Not/AZone", false, null, null, false, 0)));
    }
}

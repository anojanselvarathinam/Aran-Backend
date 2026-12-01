namespace Aran.Api.Modules.NearFix.Bookings.Models;

public sealed class TransportSetting
{
    public Guid SettingId { get; set; }
    public decimal RateLkrPerKm { get; set; }
    public Guid Version { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

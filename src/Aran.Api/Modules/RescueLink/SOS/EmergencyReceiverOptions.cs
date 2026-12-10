namespace Aran.Api.Modules.RescueLink.Sos;

public sealed class EmergencyReceiverOptions
{
    public const string SectionName = "RescueLink:Sos:DemonstrationReceiver";
    public string? PhoneNumber { get; set; }
    public string Label { get; set; } = "Olympus project demonstration receiver";
}

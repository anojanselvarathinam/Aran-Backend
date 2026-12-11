namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>
/// Reads the applicant-declared District and Availability lines from a volunteer application reason.
/// The mobile app writes the reason as labelled lines ("District: ...", "Availability: ..."). Only these
/// two labels are read; every other line (phone, address, ID number, emergency contacts) is ignored.
/// </summary>
public static class VolunteerApplicationDetailsParser
{
    public const int MaxValueLength = 100;
    private const int MaxReasonLength = 4000;
    private const string DistrictLabel = "District:";
    private const string AvailabilityLabel = "Availability:";

    public static AdminVolunteerDeclaredDetails Parse(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxReasonLength) return new(null, null);
        var lines = reason.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        return new(Read(lines, DistrictLabel), Read(lines, AvailabilityLabel));
    }

    // A missing, empty, duplicated, over-long or control-character value is treated as unavailable.
    private static string? Read(string[] lines, string label)
    {
        string? found = null;
        var matches = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith(label, StringComparison.Ordinal)) continue;
            if (++matches > 1) return null;
            found = trimmed[label.Length..].Trim();
        }
        if (string.IsNullOrEmpty(found) || found.Length > MaxValueLength || found.Any(char.IsControl)) return null;
        return found;
    }
}

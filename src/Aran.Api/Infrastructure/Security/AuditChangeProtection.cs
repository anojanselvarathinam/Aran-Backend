using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Aran.Api.Infrastructure.Security;

// Default-deny schema: a key blacklist cannot prevent secrets hidden in free-form values.
// Extend only with reviewed, non-personal fields and bounded value domains.
internal static class AuditChangeProtection
{
    public static string? Serialize(JsonElement? changes)
    {
        if (!changes.HasValue) return null;
        var root = changes.Value;
        if (root.ValueKind != JsonValueKind.Object || root.GetRawText().Length > 4096)
            throw new ValidationException("Audit changes must be a bounded object of approved operational fields.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
        {
            if (!names.Add(field.Name) || !Allowed(field))
                throw new ValidationException("Audit changes contain an unsupported field or value.");
        }
        return JsonSerializer.Serialize(root);
    }

    private static bool Allowed(JsonProperty field) => field.Name switch
    {
        "isActive" or "isAvailable" or "isVerified" => field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "experienceYears" => field.Value.TryGetInt32Safely(out var number) && number is >= 0 and <= 100,
        "rateLkrPerKm" => field.Value.ValueKind == JsonValueKind.Number
            && field.Value.TryGetDecimal(out var rate) && rate is >= 0 and <= 9999999999.99m,
        "fixedLabourChargeLkr" => field.Value.ValueKind == JsonValueKind.Number
            && field.Value.TryGetDecimal(out var charge) && charge is > 0 and <= 9999999999.99m,
        "status" => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is
            "pending" or "active" or "inactive" or "suspended" or "Pending" or "Verified" or "Rejected",
        "adminSessionRevoked" => field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "adminSessionCreated" => field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "roleCode" => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is
            "admin" or "normal_user" or "service_provider" or "donor" or "volunteer",
        "scope" => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is "shared" or "nearfix" or "rescuelink",
        "providerIdentityEvent" => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is "DocumentViewed" or "IdentityReviewed",
        _ => false
    };

    private static bool TryGetInt32Safely(this JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }

    public static JsonElement? Read(string? json)
    {
        if (json is null || json.Length > 4096) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            Serialize(document.RootElement);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is JsonException or ValidationException)
        {
            // Do not disclose unreviewed legacy/direct-SQL payloads, even to administrators.
            return null;
        }
    }
}

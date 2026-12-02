namespace Aran.Api.Modules.RescueLink.Common;

/// <summary>Shared query/validation helpers that preserve existing API contracts.</summary>
public static class RescueLinkQueryRules
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 200;

    public static bool TryNormalizePaging(int? take, out int pageSize, out string? error)
    {
        pageSize = take ?? DefaultPageSize;
        if (pageSize < 1)
        {
            error = "take must be at least 1 when provided.";
            return false;
        }

        if (pageSize > MaxPageSize)
        {
            error = $"take cannot exceed {MaxPageSize}.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool HasPartialCoordinates(double? latitude, double? longitude) =>
        latitude.HasValue ^ longitude.HasValue;

    public static string? ValidateDateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from.HasValue && to.HasValue && from >= to)
            return "from must be earlier than to.";
        return null;
    }
}

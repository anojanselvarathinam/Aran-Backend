using System.Globalization;

namespace Aran.Api.Modules.NearFix.Bookings.Controllers;

internal static class BookingCreationDateFilter
{
    private static readonly string[] TimestampFormats =
        ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    internal static bool TryReadBound(IQueryCollection query, string key, out DateTimeOffset? bound)
    {
        bound = null;
        if (!query.TryGetValue(key, out var values))
            return true;

        if (values.Count != 1 || values[0] is not { } value ||
            !(value.EndsWith('Z') || (value.Length >= 6 && value[^6] is '+' or '-' && value[^3] == ':')) ||
            !DateTimeOffset.TryParseExact(value, TimestampFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
            return false;

        bound = timestamp.ToUniversalTime();
        return true;
    }
}

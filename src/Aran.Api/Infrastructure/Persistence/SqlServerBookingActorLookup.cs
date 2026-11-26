using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

internal sealed class BookingActorMapping
{
    // Each identity value is limited to 400 UTF-16 code units. The pair plus
    // two int byte lengths fits within SQL Server's nonclustered index key limit.
    internal const int MaxIdentityLength = 400;

    public long Id { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public Guid ParticipantId { get; init; }
    public BookingActorRole Role { get; init; }
}

internal sealed class SqlServerBookingActorLookup(AranDbContext context) : IBookingActorLookup
{
    public async Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
        string issuer, string subject, CancellationToken cancellationToken)
    {
        if (issuer.Length > BookingActorMapping.MaxIdentityLength ||
            subject.Length > BookingActorMapping.MaxIdentityLength ||
            (context.Database.IsNpgsql() && (issuer.Contains('\0') || subject.Contains('\0'))))
            return [];

        var candidates = await context.Set<BookingActorMapping>()
            .AsNoTracking()
            .Where(mapping => mapping.Issuer == issuer && mapping.Subject == subject)
            .Select(mapping => new { mapping.Issuer, mapping.Subject, mapping.ParticipantId, mapping.Role })
            .ToArrayAsync(cancellationToken);

        // SQL Server equality pads strings with spaces, even under a binary collation.
        return candidates
            .Where(mapping => string.Equals(mapping.Issuer, issuer, StringComparison.Ordinal)
                && string.Equals(mapping.Subject, subject, StringComparison.Ordinal))
            .Select(mapping => new BookingActor(mapping.ParticipantId, mapping.Role))
            .ToArray();
    }
}

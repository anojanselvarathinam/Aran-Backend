using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class GuestRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

// Selected by trusted feature code, never bound from an HTTP request.
public enum GuestRequestKind { EligibleNonEmergency, Sos, EssentialHumanitarian }
public sealed record GuestAcceptance(bool Accepted, string? Reference);
public sealed record GuestQuotaResult(bool Accepted, bool Replayed, string? Reference, GuestUsageResponse Usage);

public sealed class GuestService(AranDbContext db, TimeProvider clock)
{
    public const int MaximumRequests = 3;
    public const string AgreementVersion = "ARAN-GUEST-v1";
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static GuestRequestException InvalidSession() => new(401, "The guest session is invalid or no longer active.");
    private static GuestUsageResponse Usage(int used) => new(used, MaximumRequests - used, used >= MaximumRequests);
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<GuestSessionResponse> CreateAsync(GuestCreateRequest request, CancellationToken ct)
    {
        if (!request.AgreementAccepted ||
            !string.Equals(request.AgreementVersion, AgreementVersion, StringComparison.Ordinal))
            throw new GuestRequestException(400, "A valid guest agreement acceptance is required.");
        var token = "guest." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = Now;
        var guest = new GuestAccount
        {
            GuestId = Guid.NewGuid(),
            CreatedAtUtc = now,
            AgreementVersion = AgreementVersion,
            AgreementAcceptedAtUtc = now
        };
        var session = new GuestSession { SessionId = Guid.NewGuid(), GuestId = guest.GuestId,
            TokenHash = Hash(token), CreatedAtUtc = now, ExpiresAtUtc = now.Add(SessionLifetime) };
        db.GuestAccounts.Add(guest);
        db.GuestSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return new(guest.GuestId, token, "Guest", session.ExpiresAtUtc, Usage(0));
    }

    public async Task<GuestMeResponse> RestoreAsync(string token, CancellationToken ct)
    {
        var session = await SessionAsync(token, ct);
        var used = await db.GuestAccounts.Where(x => x.GuestId == session.GuestId).Select(x => x.UsedRequests).SingleAsync(ct);
        return new(session.GuestId, session.ExpiresAtUtc, Usage(used));
    }

    private async Task<GuestSession> SessionAsync(string token, CancellationToken ct)
    {
        if (token.Length != 70 || !token.StartsWith("guest.", StringComparison.Ordinal)) throw InvalidSession();
        var hash = Hash(token);
        var now = Now;
        return await db.GuestSessions.AsNoTracking().Where(x => x.TokenHash == hash && x.RevokedAtUtc == null && x.ExpiresAtUtc > now)
            .Where(x => db.GuestAccounts.Any(g => g.GuestId == x.GuestId &&
                g.ConvertedUserId == null &&
                g.AgreementAcceptedAtUtc != null &&
                g.AgreementVersion == AgreementVersion))
            .SingleOrDefaultAsync(ct) ?? throw InvalidSession();
    }

    // Must run inside a transaction. UPDATE serializes all guest mutations across server instances;
    // revalidate after waiting for the lock to close revocation/conversion/expiry races.
    private async Task<GuestAccount> LockAsync(string token, CancellationToken ct)
    {
        // Resolve the token without a preceding database read so SQLite can acquire its write lock
        // without a read-to-write upgrade; PostgreSQL locks the matched guest row.
        if (token.Length != 70 || !token.StartsWith("guest.", StringComparison.Ordinal)) throw InvalidSession();
        var hash = Hash(token);
        await db.GuestAccounts.Where(g => db.GuestSessions.Any(s => s.GuestId == g.GuestId && s.TokenHash == hash))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version + 1), ct);
        var session = await SessionAsync(token, ct);
        return await db.GuestAccounts.AsNoTracking().SingleAsync(x => x.GuestId == session.GuestId, ct);
    }

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var guest = await LockAsync(token, ct);
        await RevokeGuestAsync(guest.GuestId, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<GuestLocationResponse> SaveLocationAsync(string token, GuestLocationRequest request, CancellationToken ct)
    {
        var now = Now;
        if (request.RequestReference == Guid.Empty || request.Latitude is not double lat || !double.IsFinite(lat) || lat < -90 || lat > 90
            || request.Longitude is not double lon || !double.IsFinite(lon) || lon < -180 || lon > 180
            || request.AccuracyMeters is not double accuracy || !double.IsFinite(accuracy) || accuracy < 0 || accuracy > 100000
            || request.CapturedAt is not DateTimeOffset captured || captured.UtcDateTime < now.AddHours(-24) || captured.UtcDateTime > now.AddMinutes(5))
            throw new GuestRequestException(400, "Provide a request reference, valid coordinates and accuracy, and a timestamp within the past 24 hours or five minutes ahead.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var guest = await LockAsync(token, ct);
        var location = await db.GuestLocations.SingleOrDefaultAsync(x => x.GuestId == guest.GuestId && x.RequestReference == request.RequestReference, ct);
        if (location is null)
        {
            location = new() { LocationId = Guid.NewGuid(), GuestId = guest.GuestId, RequestReference = request.RequestReference };
            db.GuestLocations.Add(location);
        }
        location.Latitude = lat; location.Longitude = lon; location.AccuracyMeters = accuracy;
        location.CapturedAtUtc = captured.UtcDateTime; location.ReceivedAtUtc = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(location.LocationId, location.RequestReference, location.ReceivedAtUtc);
    }

    // Future feature adapters must persist the accepted operation using this SAME DbContext/transaction.
    // No external side effects or transaction commits in accept; use a transactional outbox if needed.
    // feature + requestHash must be server-derived from validated feature/payload, not client classifications.
    public async Task<GuestQuotaResult> AcceptAsync(string token, string key, string feature, string requestHash,
        GuestRequestKind kind, Func<AranDbContext, CancellationToken, Task<GuestAcceptance>> accept, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || string.IsNullOrWhiteSpace(feature) || feature.Length > 64
            || requestHash.Length != 64 || !requestHash.All(Uri.IsHexDigit) || !Enum.IsDefined(kind))
            throw new GuestRequestException(400, "Invalid request identity.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var guest = await LockAsync(token, ct);
            var counted = kind == GuestRequestKind.EligibleNonEmergency;
            var previous = await db.GuestRequestUsage.AsNoTracking().SingleOrDefaultAsync(x => x.GuestId == guest.GuestId && x.IdempotencyKey == key, ct);
            if (previous is not null)
            {
                if (previous.Feature != feature || previous.RequestHash != requestHash || previous.CountsTowardQuota != counted)
                    throw new GuestRequestException(409, "The idempotency key belongs to a different request.");
                return new(true, true, previous.AcceptedReference, Usage(guest.UsedRequests));
            }
            if (counted && guest.UsedRequests >= MaximumRequests)
                throw new GuestRequestException(403, "Guest request allowance exhausted. Register or log in to continue.");
            var result = await accept(db, ct);
            if (!result.Accepted)
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return new(false, false, null, Usage(guest.UsedRequests));
            }
            if (string.IsNullOrWhiteSpace(result.Reference) || result.Reference.Length > 128)
                throw new InvalidOperationException("Accepted requests require a durable reference.");
            db.GuestRequestUsage.Add(new() { UsageId = Guid.NewGuid(), GuestId = guest.GuestId, IdempotencyKey = key,
                Feature = feature, RequestHash = requestHash, CountsTowardQuota = counted, AcceptedReference = result.Reference, AcceptedAtUtc = Now });
            if (counted)
                await db.GuestAccounts.Where(x => x.GuestId == guest.GuestId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedRequests, x => x.UsedRequests + 1), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(true, false, result.Reference, Usage(guest.UsedRequests + (counted ? 1 : 0)));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<GuestConversionResponse> ConvertAsync(string token, ClaimsPrincipal principal, MobileSessionService mobile, CancellationToken ct)
    {
        if (principal.Identity?.IsAuthenticated != true || !Guid.TryParse(principal.FindFirst("sub")?.Value, out var userId)
            || !principal.HasClaim(x => x.Type == "msid")) throw new GuestRequestException(401, "Registered mobile authentication is required.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Consistent lock order: registered account first, guest second.
        await AuthenticationLock.UserAsync(db, userId, ct);
        if (!await mobile.ValidateAccessAsync(principal, ct)) throw new GuestRequestException(401, "The registered session is no longer active.");
        if (!await db.RegistrationOtpChallenges.AnyAsync(x => x.UserId == userId && x.ConsumedAt != null, ct))
            throw new GuestRequestException(403, "Verified registration is required to link guest history.");
        var guest = await LockAsync(token, ct);
        var now = Now;
        await db.GuestAccounts.Where(x => x.GuestId == guest.GuestId && x.ConvertedUserId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConvertedUserId, userId).SetProperty(x => x.ConvertedAtUtc, now), ct);
        await RevokeGuestAsync(guest.GuestId, ct);
        await transaction.CommitAsync(ct);
        return new(guest.GuestId, userId);
    }

    private Task<int> RevokeGuestAsync(Guid guestId, CancellationToken ct) => db.GuestSessions
        .Where(x => x.GuestId == guestId && x.RevokedAtUtc == null)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, Now), ct);
}

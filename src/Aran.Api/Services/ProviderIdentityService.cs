using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public interface IPrivateNicStorage
{
    Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct);
    Task<Stream> OpenReadAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

// Production remains unavailable until an approved encrypted private store is configured.
public sealed class UnavailablePrivateNicStorage : IPrivateNicStorage
{
    public Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct) => throw new PrivateNicStorageUnavailableException();
    public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => throw new PrivateNicStorageUnavailableException();
    public Task DeleteAsync(string key, CancellationToken ct) => throw new PrivateNicStorageUnavailableException();
}
public sealed class PrivateNicStorageUnavailableException : Exception;
public sealed class ProviderIdentityConflictException(string message) : Exception(message);
public sealed class ProviderIdentityNotFoundException : Exception;

public sealed record ProviderIdentityResponse(Guid ApplicationId, string Status, bool FrontUploaded, bool BackUploaded,
    DateTime? FrontUploadedAtUtc, DateTime? BackUploadedAtUtc, DateTime? SubmittedAtUtc,
    Guid? ReviewedBy, DateTime? ReviewedAtUtc, string? ReviewReason,
    bool FaceUploaded = false, DateTime? FaceUploadedAtUtc = null);

public sealed class ProviderIdentityService(AranDbContext db, TimeProvider clock, IHttpContextAccessor http,
    IAuthorizationService authorization, IPrivateNicStorage storage, IConfiguration configuration, IAuditLogWriter audit)
{
    private int MaximumBytes => configuration.GetValue("ProviderIdentity:MaxImageBytes", 10 * 1024 * 1024);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private Guid UserId()
    {
        var claims = http.HttpContext?.User.Identities.Where(x => x.IsAuthenticated).SelectMany(x => x.FindAll("sub")).ToArray();
        if (claims is not { Length: 1 } || !Guid.TryParse(claims[0].Value, out var id) || id == Guid.Empty)
            throw new UnauthorizedAccessException("Registered authentication is required.");
        return id;
    }
    private async Task<Guid> AdminAsync(CancellationToken ct)
    {
        var id = UserId();
        if (!(await authorization.AuthorizeAsync(http.HttpContext!.User, null, "SharedAdmin")).Succeeded
            || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct)
            || !await db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", ct))
            throw new UnauthorizedAccessException("Administrator review is required.");
        return id;
    }
    private async Task<RoleApplication> ApplicantAsync(Guid applicationId, CancellationToken ct)
    {
        var id = UserId();
        var application = await db.RoleApplications.AsNoTracking().Include(x => x.Role)
            .SingleOrDefaultAsync(x => x.ApplicationId == applicationId && x.UserId == id, ct)
            ?? throw new ProviderIdentityNotFoundException();
        // Identity documents are used by NearFix provider and RescueLink volunteer applications.
        if ((application.Role.RoleCode, application.Role.Scope) is not (("service_provider", "nearfix") or ("volunteer", "rescuelink")))
            throw new ProviderIdentityNotFoundException();
        if (!await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct))
            throw new UnauthorizedAccessException("Active verified registration is required.");
        // Providers must also have finished registration email OTP; volunteers apply from an active signed-in account.
        if (application.Role.RoleCode == "service_provider"
            && !await db.RegistrationOtpChallenges.AnyAsync(x => x.UserId == id && x.ConsumedAt != null, ct))
            throw new UnauthorizedAccessException("Active verified registration is required.");
        return application;
    }
    private static ProviderIdentityResponse Response(ProviderIdentityCase item) => new(item.ApplicationId, item.Status.ToString(),
        item.FrontStorageKey is not null, item.BackStorageKey is not null, item.FrontUploadedAtUtc, item.BackUploadedAtUtc,
        item.SubmittedAtUtc, item.ReviewedBy, item.ReviewedAtUtc, item.ReviewReason,
        item.FaceStorageKey is not null, item.FaceUploadedAtUtc);
    private async Task LockAsync(Guid applicationId, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT application_id FROM public.role_applications WHERE application_id = {applicationId} FOR UPDATE", ct);
    }
    private async Task<ProviderIdentityCase> CaseAsync(Guid applicationId, Guid owner, CancellationToken ct)
    {
        var item = await db.ProviderIdentityCases.SingleOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (item is not null) return item;
        item = new ProviderIdentityCase { ApplicationId = applicationId, UserId = owner };
        db.ProviderIdentityCases.Add(item);
        return item;
    }

    public async Task<ProviderIdentityResponse> GetMineAsync(Guid id, CancellationToken ct)
    {
        await ApplicantAsync(id, ct);
        var item = await db.ProviderIdentityCases.AsNoTracking().SingleOrDefaultAsync(x => x.ApplicationId == id, ct);
        return item is null ? new(id, "Draft", false, false, null, null, null, null, null, null) : Response(item) with { ReviewedBy = null };
    }

    public async Task<ProviderIdentityResponse> UploadAsync(Guid id, string side, IFormFile file, CancellationToken ct)
    {
        if (side is not ("front" or "back" or "face")) throw new ValidationException("Document side must be front, back or face.");
        if (MaximumBytes is < 1024 or > 20 * 1024 * 1024) throw new InvalidOperationException("ProviderIdentity:MaxImageBytes must be between 1 KB and 20 MB.");
        if (file is null || file.Length == 0 || file.Length > MaximumBytes) throw new ValidationException("The image is empty or exceeds the configured size limit.");
        await using var input = file.OpenReadStream();
        await using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, ct);
        if (buffer.Length != file.Length || buffer.Length > MaximumBytes) throw new ValidationException("Invalid image length.");
        var bytes = buffer.ToArray();
        var contentType = DetectImage(bytes) ?? throw new ValidationException("A valid JPEG or PNG image is required.");
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(id, ct);
        var application = await ApplicantAsync(id, ct);
        if (application.Status != RoleApplicationStatus.Pending) throw new ProviderIdentityConflictException("Only a pending application accepts documents.");
        var item = await CaseAsync(id, application.UserId, ct);
        if (item.Status is not (ProviderIdentityStatus.Draft or ProviderIdentityStatus.CorrectionRequired))
            throw new ProviderIdentityConflictException("A submitted identity case requires an Admin correction request before replacement.");
        if (side != "face" && digest == (side == "front" ? item.BackSha256 : item.FrontSha256))
            throw new ValidationException("Front and back images must be different.");
        var previousKey = side switch { "front" => item.FrontStorageKey, "back" => item.BackStorageKey, _ => item.FaceStorageKey };
        await storage.PutAsync(key, bytes, contentType, ct);
        try
        {
            if (side == "front") { item.FrontStorageKey = key; item.FrontSha256 = digest; item.FrontContentType = contentType; item.FrontUploadedAtUtc = Now; }
            else if (side == "back") { item.BackStorageKey = key; item.BackSha256 = digest; item.BackContentType = contentType; item.BackUploadedAtUtc = Now; }
            else { item.FaceStorageKey = key; item.FaceSha256 = digest; item.FaceContentType = contentType; item.FaceUploadedAtUtc = Now; }
            item.SubmittedAtUtc = null;
            item.ReviewedAtUtc = null; item.ReviewedBy = null; item.ReviewReason = null;
            item.Version++;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            try { await storage.DeleteAsync(key, CancellationToken.None); } catch { /* orphan cleanup requires operations */ }
            throw;
        }
        if (previousKey is not null)
        {
            try { await storage.DeleteAsync(previousKey, CancellationToken.None); }
            catch { /* The new document is committed; orphan cleanup requires operations. */ }
        }
        return Response(item) with { ReviewedBy = null };
    }

    public async Task<ProviderIdentityResponse> SubmitAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(id, ct);
        var application = await ApplicantAsync(id, ct);
        if (application.Status != RoleApplicationStatus.Pending) throw new ProviderIdentityConflictException("The provider application is no longer pending.");
        var item = await db.ProviderIdentityCases.SingleOrDefaultAsync(x => x.ApplicationId == id, ct);
        if (item is null || item.FrontStorageKey is null || item.BackStorageKey is null || item.FrontStorageKey == item.BackStorageKey)
            throw new ProviderIdentityConflictException("Both distinct NIC images are required before submission.");
        if (item.Status is not (ProviderIdentityStatus.Draft or ProviderIdentityStatus.CorrectionRequired))
            throw new ProviderIdentityConflictException("Identity documents were already submitted.");
        item.Status = ProviderIdentityStatus.Submitted;
        item.SubmittedAtUtc = Now; item.ReviewedBy = null; item.ReviewedAtUtc = null; item.ReviewReason = null; item.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Response(item) with { ReviewedBy = null };
    }

    public async Task<ProviderIdentityResponse> GetAdminAsync(Guid id, CancellationToken ct)
    {
        await AdminAsync(ct);
        var item = await db.ProviderIdentityCases.AsNoTracking().SingleOrDefaultAsync(x => x.ApplicationId == id, ct)
            ?? throw new ProviderIdentityNotFoundException();
        return Response(item);
    }

    public async Task<(Stream Content, string ContentType)> OpenAsync(Guid id, string side, CancellationToken ct)
    {
        if (side is not ("front" or "back" or "face")) throw new ProviderIdentityNotFoundException();
        var admin = await AdminAsync(ct);
        var item = await db.ProviderIdentityCases.AsNoTracking().SingleOrDefaultAsync(x => x.ApplicationId == id, ct)
            ?? throw new ProviderIdentityNotFoundException();
        if (item.SubmittedAtUtc is null) throw new ProviderIdentityNotFoundException();
        var (key, type) = side switch
        {
            "front" => (item.FrontStorageKey, item.FrontContentType),
            "back" => (item.BackStorageKey, item.BackContentType),
            _ => (item.FaceStorageKey, item.FaceContentType)
        };
        if (key is null || type is null) throw new ProviderIdentityNotFoundException();
        var stream = await storage.OpenReadAsync(key, ct);
        try { await AuditAsync(admin, id, "DocumentViewed", ct); }
        catch { await stream.DisposeAsync(); throw; }
        return (stream, type);
    }

    public async Task<ProviderIdentityResponse> ReviewAsync(Guid id, string decision, string? reason, CancellationToken ct)
    {
        var status = decision switch
        {
            "approve" => ProviderIdentityStatus.Approved,
            "reject" => ProviderIdentityStatus.Rejected,
            "correction" => ProviderIdentityStatus.CorrectionRequired,
            _ => throw new ValidationException("Unknown identity review decision.")
        };
        if (status != ProviderIdentityStatus.Approved && (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000))
            throw new ValidationException("A correction or rejection reason is required (maximum 1000 characters).");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(id, ct);
        var admin = await AdminAsync(ct);
        var item = await db.ProviderIdentityCases.SingleOrDefaultAsync(x => x.ApplicationId == id, ct)
            ?? throw new ProviderIdentityNotFoundException();
        if (!await db.RoleApplications.AnyAsync(x => x.ApplicationId == id && x.Status == RoleApplicationStatus.Pending, ct))
            throw new ProviderIdentityConflictException("The provider application is no longer pending.");
        if (item.UserId == admin) throw new UnauthorizedAccessException("Administrators cannot review their own documents.");
        if (item.Status != ProviderIdentityStatus.Submitted
            && !(status == ProviderIdentityStatus.CorrectionRequired && item.Status == ProviderIdentityStatus.Approved))
            throw new ProviderIdentityConflictException("Only submitted documents or an approved identity needing correction can be reviewed.");
        item.Status = status; item.ReviewedBy = admin; item.ReviewedAtUtc = Now;
        item.ReviewReason = status == ProviderIdentityStatus.Approved ? null : reason!.Trim(); item.Version++;
        await db.SaveChangesAsync(ct);
        await AuditAsync(admin, id, "IdentityReviewed", ct, status);
        await transaction.CommitAsync(ct);
        return Response(item);
    }

    private async Task AuditAsync(Guid admin, Guid id, string eventName, CancellationToken ct, ProviderIdentityStatus? decision = null)
    {
        var application = await db.RoleApplications.AsNoTracking().Where(x => x.ApplicationId == id)
            .Select(x => new { x.UserId, x.Role.RoleCode, x.Role.Scope }).SingleOrDefaultAsync(ct);
        if (application is { RoleCode: "volunteer", Scope: "rescuelink" })
        {
            // Volunteer identity events belong to RescueLink; the target is the applicant account.
            // Only the event name and the bounded decision are recorded, never document or personal data.
            var volunteerChanges = decision is ProviderIdentityStatus status
                ? System.Text.Json.JsonSerializer.SerializeToElement(new
                    { providerIdentityEvent = eventName, roleCode = "volunteer", scope = "rescuelink", decision = status.ToString() })
                : System.Text.Json.JsonSerializer.SerializeToElement(new
                    { providerIdentityEvent = eventName, roleCode = "volunteer", scope = "rescuelink" });
            audit.Stage(new AuditLogWriteRequest(admin, AuditModule.RescueLink, AuditAction.StatusChanged,
                AuditEntityType.User, application.UserId, NewValues: volunteerChanges), ct);
        }
        else
        {
            var changes = System.Text.Json.JsonSerializer.SerializeToElement(new { providerIdentityEvent = eventName });
            audit.Stage(new AuditLogWriteRequest(admin, AuditModule.NearFix, AuditAction.StatusChanged,
                AuditEntityType.Provider, id, NewValues: changes), ct);
        }
        await db.SaveChangesAsync(ct);
    }

    // Parse actual structure as well as magic bytes; reject truncation/trailing payloads.
    internal static string? DetectImage(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 33 && data[..8].SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }))
        {
            var pos = 8; var sawHeader = false; var sawData = false;
            while (pos + 12 <= data.Length)
            {
                var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
                if (length > data.Length - pos - 12) return null;
                var type = data.Slice(pos + 4, 4);
                if (!sawHeader && (!type.SequenceEqual("IHDR"u8) || length != 13)) return null;
                if (!sawHeader && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 8)..]) == 0
                    || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 12)..]) == 0)) return null;
                if (type.SequenceEqual("IDAT"u8)) sawData = true;
                var crc = Crc32(data.Slice(pos + 4, (int)length + 4));
                if (crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 8 + (int)length))) return null;
                sawHeader = true; pos += (int)length + 12;
                if (type.SequenceEqual("IEND"u8)) return length == 0 && sawData && pos == data.Length ? "image/png" : null;
            }
        }
        if (data.Length >= 12 && data[0] == 0xff && data[1] == 0xd8 && data[^2] == 0xff && data[^1] == 0xd9)
        {
            var pos = 2; var sawFrame = false;
            while (pos < data.Length - 2)
            {
                if (data[pos++] != 0xff) return null;
                while (pos < data.Length && data[pos] == 0xff) pos++;
                if (pos >= data.Length) return null;
                var marker = data[pos++];
                if (marker is 0xd8 or 0xd9 || marker is >= 0xd0 and <= 0xd7) return null;
                if (pos + 2 > data.Length) return null;
                var length = (data[pos] << 8) | data[pos + 1];
                if (length < 2 || pos + length > data.Length) return null;
                if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc)) sawFrame = true;
                if (marker == 0xda) return sawFrame && pos + length < data.Length - 2 ? "image/jpeg" : null;
                pos += length;
            }
        }
        return null;
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint value = uint.MaxValue;
        foreach (var item in bytes)
        {
            value ^= item;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
        }
        return ~value;
    }
}

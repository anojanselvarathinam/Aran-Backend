using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderProvisioningService(AranDbContext db, IHttpContextAccessor http,
    TimeProvider clock, IAuditLogWriter audit)
{
    public async Task<ProviderResponse> CreateAsync(ProviderCreateRequest request, CancellationToken ct)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if ((request.Latitude is double lat && !double.IsFinite(lat)) ||
            (request.Longitude is double lon && !double.IsFinite(lon)))
            throw new ValidationException("Coordinates must be finite.");
        var subjects = http.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var owner) || owner == Guid.Empty)
            throw new UnauthorizedAccessException("Registered authentication is required.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await AuthenticationLock.UserAsync(db, owner, ct);
        if (!await db.Users.AnyAsync(x => x.UserId == owner && x.AccountStatus == "active", ct) ||
            !await db.RegistrationOtpChallenges.AnyAsync(x => x.UserId == owner && x.ConsumedAt != null, ct) ||
            !await db.UserRoles.AnyAsync(x => x.UserId == owner && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix", ct))
            throw new UnauthorizedAccessException("Active verified registration and an approved provider role are required.");
        var application = await db.RoleApplications.AsNoTracking()
            .Where(x => x.UserId == owner && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix")
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ApplicationId).FirstOrDefaultAsync(ct);
        if (application is null || application.Status != RoleApplicationStatus.Approved ||
            application.ReviewedBy is null || application.ReviewedBy == owner || application.ReviewedAt is null ||
            string.IsNullOrWhiteSpace(application.Specialization) || application.ExperienceYears is null ||
            string.IsNullOrWhiteSpace(application.ServiceArea) || string.IsNullOrWhiteSpace(application.ProfessionalDescription))
            throw new RoleApplicationConflictException("A complete, Admin-approved provider application is required.");
        var identity = await db.ProviderIdentityCases.AsNoTracking().SingleOrDefaultAsync(x => x.ApplicationId == application.ApplicationId, ct);
        if (identity is null || identity.UserId != owner || identity.Status != ProviderIdentityStatus.Approved ||
            identity.ReviewedBy is null || identity.ReviewedBy == owner || identity.ReviewedAtUtc is null || identity.SubmittedAtUtc is null ||
            string.IsNullOrWhiteSpace(identity.FrontStorageKey) || string.IsNullOrWhiteSpace(identity.BackStorageKey) ||
            identity.FrontStorageKey == identity.BackStorageKey)
            throw new RoleApplicationConflictException("Human Admin approval of both submitted NIC images is required.");
        if (request.ExperienceYears != application.ExperienceYears ||
            !string.Equals(request.Description?.Trim(), application.ProfessionalDescription.Trim(), StringComparison.Ordinal))
            throw new ValidationException("Experience and description must match the approved application.");
        if (await db.Providers.AnyAsync(x => x.UserId == owner, ct))
            throw new RoleApplicationConflictException("An operational provider record already exists. Reload provider status.");
        var categories = await db.ServiceCategories.AsNoTracking()
            .Where(x => request.CategoryIds.Contains(x.CategoryId) && x.IsActive).ToArrayAsync(ct);
        if (categories.Length != request.CategoryIds.Count)
            throw new ValidationException("Every category must exist and be active.");
        var now = clock.GetUtcNow().UtcDateTime;
        var provider = new Provider {
            ProviderId = Guid.NewGuid(), UserId = owner, DisplayName = request.DisplayName.Trim(),
            Description = application.ProfessionalDescription.Trim(), ExperienceYears = application.ExperienceYears.Value,
            Latitude = request.Latitude, Longitude = request.Longitude,
            VerificationStatus = ProviderVerificationStatus.Verified, IsActive = true, IsAvailable = false,
            OfflineSinceUtc = now, InactivityCycleId = Guid.NewGuid(), CreatedAt = now, UpdatedAt = now
        };
        ProviderServiceAreaDefaults.Apply(provider, application.ServiceArea);
        foreach (var category in categories)
            provider.Categories.Add(new ProviderCategory { ProviderId = provider.ProviderId, CategoryId = category.CategoryId });
        db.Providers.Add(provider);
        audit.Stage(new AuditLogWriteRequest(owner, AuditModule.NearFix, AuditAction.Created, AuditEntityType.Provider,
            provider.ProviderId, NewValues: JsonSerializer.SerializeToElement(new { applicationId = application.ApplicationId, provisioned = true })), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ProviderResponse(provider.ProviderId, provider.DisplayName, provider.Description, provider.ExperienceYears,
            provider.VerificationStatus, false, categories.Select(x => new ProviderCategoryResponse(x.CategoryId, x.Name)).ToArray(), now, now)
            { Availability = "Offline" };
    }
}

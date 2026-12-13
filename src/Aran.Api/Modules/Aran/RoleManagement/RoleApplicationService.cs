using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Linq.Expressions;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aran.Api.Services;

public sealed class RoleApplicationService(AranDbContext db, TimeProvider clock,
    IHttpContextAccessor httpContext, IAuthorizationService authorization,
    IEmailSender? emailSender = null,
    ILogger<RoleApplicationService>? logger = null)
    : IRoleApplicationService, IRoleApplicationReviewService
{
    private static readonly Expression<Func<RoleApplication, AdminRoleApplicationResponse>> Projection = x =>
        new(x.ApplicationId, x.UserId, x.ReviewedBy, x.Role.RoleCode, x.Role.Scope, x.Reason,
            x.Status.ToString(), x.ReviewNotes, x.ReviewedAt, x.CreatedAt, x.UpdatedAt,
            x.Specialization, x.ExperienceYears, x.ServiceArea, x.ProfessionalDescription);

    public async Task<RoleApplicationResponse> CreateAsync(CreateRoleApplicationRequest request, CancellationToken cancellationToken = default)
    {
        var owner = Identity();
        Validate(request);
        var scope = request.RoleCode switch
        {
            "service_provider" => "nearfix",
            "volunteer" => "rescuelink",
            _ => throw new ValidationException("This role is not eligible for applications.")
        };
        return await InTransactionAsync(async () =>
        {
            await RequireActiveAsync(owner, cancellationToken);
            var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(
                x => x.RoleCode == request.RoleCode && x.Scope == scope, cancellationToken)
                ?? throw new RoleApplicationConflictException("The requested role is unavailable.");
            await RequireUnassignedAsync(owner, role.RoleId, cancellationToken);
            var id = Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;
            var inserted = await ExecuteAsync($"""
                INSERT INTO {Table("role_applications")}
                    (application_id, user_id, role_id, reason, status, created_at, updated_at,
                     provider_specialization, provider_experience_years, provider_service_area, provider_description)
                VALUES (@id, @user, @role, @reason, 'Pending', @now, @now, @specialization, @experience, @area, @description)
                ON CONFLICT (user_id, role_id) WHERE status = 'Pending' DO NOTHING
                """, cancellationToken, ("id", id), ("user", owner), ("role", role.RoleId), ("reason", request.Reason), ("now", now),
                ("specialization", (object?)request.Specialization?.Trim() ?? DBNull.Value),
                ("experience", (object?)request.ExperienceYears ?? DBNull.Value),
                ("area", (object?)request.ServiceArea?.Trim() ?? DBNull.Value),
                ("description", (object?)request.ProfessionalDescription?.Trim() ?? DBNull.Value));
            if (inserted != 1) throw new RoleApplicationConflictException("A pending application already exists for this role.");
            return (await DetailAsync(id, cancellationToken)).ForApplicant();
        }, cancellationToken);
    }

    public async Task<RoleApplicationPage<RoleApplicationResponse>> GetMineAsync(RoleApplicationQuery query, CancellationToken cancellationToken = default)
    {
        var owner = Identity();
        await RequireActiveAsync(owner, cancellationToken);
        var page = await PageAsync(db.RoleApplications.Where(x => x.UserId == owner), query, cancellationToken);
        return new(page.Items.Select(x => x.ForApplicant()).ToArray(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<RoleApplicationResponse?> GetMineAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var owner = Identity();
        ValidateId(id);
        await RequireActiveAsync(owner, cancellationToken);
        return (await db.RoleApplications.AsNoTracking().Where(x => x.ApplicationId == id && x.UserId == owner)
            .Select(Projection).SingleOrDefaultAsync(cancellationToken))?.ForApplicant();
    }

    public async Task<RoleApplicationResponse> WithdrawAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var owner = Identity();
        ValidateId(id);
        return await InTransactionAsync(async () =>
        {
            await RequireActiveAsync(owner, cancellationToken);
            var owned = db.RoleApplications.Where(x => x.ApplicationId == id && x.UserId == owner);
            if (!await owned.AnyAsync(cancellationToken)) throw new RoleApplicationNotFoundException();
            var now = clock.GetUtcNow().UtcDateTime;
            var count = await owned.Where(x => x.Status == RoleApplicationStatus.Pending).ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, RoleApplicationStatus.Withdrawn).SetProperty(x => x.UpdatedAt, now), cancellationToken);
            RequireTransition(count);
            return (await DetailAsync(id, cancellationToken)).ForApplicant();
        }, cancellationToken);
    }

    public async Task<RoleApplicationPage<AdminRoleApplicationResponse>> GetAsync(RoleApplicationQuery query, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        var page = await PageAsync(db.RoleApplications, query, cancellationToken);
        return page with { Items = await WithApplicantDetailsAsync(page.Items, cancellationToken) };
    }

    public async Task<AdminRoleApplicationResponse> GetDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        ValidateId(id);
        return (await WithApplicantDetailsAsync([await DetailAsync(id, cancellationToken)], cancellationToken))[0];
    }

    /// <summary>Adds the applicant's registered name, mobile and email (admin views only).</summary>
    private async Task<AdminRoleApplicationResponse[]> WithApplicantDetailsAsync(IReadOnlyList<AdminRoleApplicationResponse> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0) return [];
        var userIds = items.Select(x => x.UserId).Distinct().ToArray();
        var profiles = await db.UserProfiles.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.DisplayName, x.MobileNumber }).ToDictionaryAsync(x => x.UserId, cancellationToken);
        var logins = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.LoginIdentifier }).ToDictionaryAsync(x => x.UserId, x => x.LoginIdentifier, cancellationToken);
        return items.Select(item =>
        {
            profiles.TryGetValue(item.UserId, out var profile);
            logins.TryGetValue(item.UserId, out var login);
            return item with
            {
                ApplicantName = string.IsNullOrWhiteSpace(profile?.DisplayName) ? null : profile.DisplayName,
                ApplicantMobile = string.IsNullOrWhiteSpace(profile?.MobileNumber) ? null : profile.MobileNumber,
                ApplicantEmail = login is not null && login.Contains('@') ? login : null
            };
        }).ToArray();
    }

    public async Task<ProviderOnboardingStatus> GetProviderStatusAsync(CancellationToken cancellationToken = default)
    {
        var user = Identity();
        await RequireActiveAsync(user, cancellationToken);
        var application = await db.RoleApplications.AsNoTracking().Where(x => x.UserId == user && x.Role.RoleCode == "service_provider")
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ApplicationId).FirstOrDefaultAsync(cancellationToken);
        var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user, cancellationToken);
        var identityCase = application is null ? null : await db.ProviderIdentityCases.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ApplicationId == application.ApplicationId, cancellationToken);
        var identity = identityCase?.Status switch
        {
            ProviderIdentityStatus.Approved => "Approved",
            ProviderIdentityStatus.Rejected => "Rejected",
            ProviderIdentityStatus.CorrectionRequired => "CorrectionRequired",
            ProviderIdentityStatus.Submitted => "Submitted",
            null when provider?.VerificationStatus == Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Verified => "Approved",
            null when provider?.VerificationStatus == Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Rejected => "Rejected",
            _ => "Pending"
        };
        var assigned = await db.UserRoles.AnyAsync(x => x.UserId == user && x.Role.RoleCode == "service_provider" && x.Role.Scope == "nearfix", cancellationToken);
        // NIC review is optional for approval, so access follows the Admin's approval and the verified
        // provider profile; only a rejected NIC or one returned for correction withholds access. (Approval
        // itself is refused while submitted NIC photos are unreviewed, rejected or need correction.)
        return new(application?.ApplicationId, application?.Status.ToString(), identity,
            assigned && (application is null || application.Status == RoleApplicationStatus.Approved)
                && identity is not ("Rejected" or "CorrectionRequired")
                && provider is { IsActive: true, VerificationStatus: Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Verified },
            application?.Status == RoleApplicationStatus.Pending && identityCase?.Status is null or ProviderIdentityStatus.Draft or ProviderIdentityStatus.CorrectionRequired);
    }

    public Task<AdminRoleApplicationResponse> ApproveAsync(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken = default)
        => ReviewAsync(id, request, approve: true, cancellationToken);

    public Task<AdminRoleApplicationResponse> RejectAsync(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken = default)
        => ReviewAsync(id, request, approve: false, cancellationToken);

    private async Task<AdminRoleApplicationResponse> ReviewAsync(Guid id, ReviewRoleApplicationRequest request, bool approve, CancellationToken cancellationToken)
    {
        ValidateId(id);
        Validate(request);
        if (!approve && string.IsNullOrWhiteSpace(request.ReviewNotes))
            throw new ValidationException("Applicant-visible review notes are required for rejection.");
        var result = await InTransactionAsync(async () =>
        {
            // JWT policy alone is insufficient for mutations: recheck the persisted account
            // and admin/shared assignment in the same serializable transaction as the review.
            var admin = await RequireAdminAsync(cancellationToken);
            var application = await DetailAsync(id, cancellationToken);
            if (application.UserId == admin) throw new UnauthorizedAccessException("Administrators cannot review their own applications.");
            if (application.Status != "Pending") throw new RoleApplicationConflictException("Only pending applications can be reviewed.");
            if (approve)
            {
                // Provider NIC review is optional: an Admin may approve a provider straight
                // after registration, with or without submitted/approved NIC images.
                if (application.RoleCode == "service_provider" && (application.Specialization is null || application.ExperienceYears is null
                    || application.ServiceArea is null || application.ProfessionalDescription is null))
                    throw new RoleApplicationConflictException("This legacy provider application lacks professional details; reject it with resubmission instructions.");
                if (!Eligible(application.RoleCode, application.Scope))
                    throw new RoleApplicationConflictException("The requested role is no longer eligible.");
                var accountStatus = await db.Users.Where(x => x.UserId == application.UserId)
                    .Select(x => x.AccountStatus).SingleOrDefaultAsync(cancellationToken);
                if (accountStatus == "pending")
                    throw new RoleApplicationConflictException(
                        "The applicant has not verified their email address yet. Approve the application after they enter the registration code.");
                if (accountStatus != "active")
                    throw new RoleApplicationConflictException("The applicant is no longer eligible for approval.");
                if (application.RoleCode == "service_provider")
                    await RequireProviderIdentityAllowsApprovalAsync(id, cancellationToken);
            }
            var roleId = await db.RoleApplications.Where(x => x.ApplicationId == id).Select(x => x.RoleId).SingleAsync(cancellationToken);
            if (approve) await RequireUnassignedAsync(application.UserId, roleId, cancellationToken);
            var now = clock.GetUtcNow().UtcDateTime;
            var notes = string.IsNullOrWhiteSpace(request.ReviewNotes) ? null : request.ReviewNotes;
            var status = approve ? RoleApplicationStatus.Approved : RoleApplicationStatus.Rejected;
            var count = await db.RoleApplications.Where(x => x.ApplicationId == id && x.Status == RoleApplicationStatus.Pending)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, status)
                    .SetProperty(x => x.ReviewedBy, (Guid?)admin).SetProperty(x => x.ReviewNotes, notes)
                    .SetProperty(x => x.ReviewedAt, (DateTime?)now).SetProperty(x => x.UpdatedAt, now), cancellationToken);
            RequireTransition(count);
            if (approve)
            {
                var inserted = await ExecuteAsync($"""
                    INSERT INTO {Table("user_roles")} (user_id, role_id, assigned_at)
                    VALUES (@user, @role, @now) ON CONFLICT (user_id, role_id) DO NOTHING
                    """, cancellationToken, ("user", application.UserId), ("role", roleId), ("now", new DateTimeOffset(now)));
                if (inserted != 1) throw new RoleApplicationConflictException("The requested role is already assigned.");
                if (application.RoleCode == "service_provider")
                    await ProvisionProviderAsync(application.UserId, application.Specialization, application.ExperienceYears,
                        application.ProfessionalDescription, application.ServiceArea, now, cancellationToken);
            }
            if (application.RoleCode == "service_provider")
            {
                var values = System.Text.Json.JsonSerializer.Serialize(new { applicationId = id, applicationStatus = status.ToString() });
                var json = db.Database.IsNpgsql() ? "CAST(@values AS jsonb)" : "@values";
                await ExecuteAsync($"""
                    INSERT INTO {Table("audit_logs")} (audit_id, actor_user_id, module, action, entity_type, entity_id, new_values, created_at)
                    VALUES (@audit, @admin, 'NearFix', 'StatusChanged', 'User', @user, {json}, @now)
                    """, cancellationToken, ("audit", Guid.NewGuid()), ("admin", admin), ("user", application.UserId), ("values", values), ("now", now));
            }
            return await DetailAsync(id, cancellationToken);
        }, cancellationToken);
        await SendDecisionEmailAsync(result, approve, request.ReviewNotes, cancellationToken);
        return result;
    }


    // NIC photos are optional, but submitted documents are never bypassed: a provider whose NIC is
    // awaiting review, rejected or returned for correction cannot be approved until an Admin approves
    // the NIC. An unsubmitted draft (an incomplete upload) counts as no NIC.
    private async Task RequireProviderIdentityAllowsApprovalAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var status = await db.ProviderIdentityCases.AsNoTracking().Where(x => x.ApplicationId == applicationId)
            .Select(x => (ProviderIdentityStatus?)x.Status).SingleOrDefaultAsync(cancellationToken);
        var message = status switch
        {
            ProviderIdentityStatus.Submitted =>
                "The provider's submitted NIC photos have not been reviewed yet. Approve the NIC before approving the provider.",
            ProviderIdentityStatus.Rejected =>
                "The provider's NIC was rejected, so the provider cannot be approved.",
            ProviderIdentityStatus.CorrectionRequired =>
                "The provider must resubmit corrected NIC photos, and the NIC must be approved, before the provider can be approved.",
            _ => null
        };
        if (message is not null) throw new RoleApplicationConflictException(message);
    }

    // The applicant already chose services, experience and description at registration, so the
    // operational provider profile is created with the approval instead of asking again in the app.
    // If no chosen service matches an active category, nothing is created and the in-app
    // "Activate provider profile" step remains the fallback.
    private async Task ProvisionProviderAsync(Guid userId, string? specialization, int? experienceYears,
        string? description, string? serviceArea, DateTime now, CancellationToken ct)
    {
        if (experienceYears is null || string.IsNullOrWhiteSpace(description) ||
            await db.Providers.AnyAsync(x => x.UserId == userId, ct)) return;
        static string Key(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var wanted = (specialization ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Key).Where(x => x.Length > 0).ToHashSet();
        var categories = (await db.ServiceCategories.AsNoTracking().Where(x => x.IsActive).ToArrayAsync(ct))
            .Where(x => wanted.Contains(Key(x.Name))).ToArray();
        if (categories.Length == 0) return;
        var displayName = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => x.DisplayName).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = await db.Users.AsNoTracking().Where(x => x.UserId == userId).Select(x => x.Username).SingleOrDefaultAsync(ct);
        var provider = new Aran.Api.Modules.NearFix.Providers.Provider
        {
            ProviderId = Guid.NewGuid(), UserId = userId,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Service Provider" : displayName.Trim(),
            Description = description.Trim(), ExperienceYears = experienceYears.Value,
            VerificationStatus = Aran.Api.Modules.NearFix.Providers.ProviderVerificationStatus.Verified,
            IsActive = true, IsAvailable = false, OfflineSinceUtc = now, InactivityCycleId = Guid.NewGuid(),
            CreatedAt = now, UpdatedAt = now
        };
        Aran.Api.Modules.NearFix.Providers.ProviderServiceAreaDefaults.Apply(provider, serviceArea);
        foreach (var category in categories)
            provider.Categories.Add(new Aran.Api.Modules.NearFix.Providers.ProviderCategory
                { ProviderId = provider.ProviderId, CategoryId = category.CategoryId });
        db.Providers.Add(provider);
        await db.SaveChangesAsync(ct);
    }
    private async Task SendDecisionEmailAsync(
        AdminRoleApplicationResponse application,
        bool approved,
        string? reviewNotes,
        CancellationToken cancellationToken)
    {
        if (emailSender is null)
        {
            return;
        }

        var recipient = await db.Users.AsNoTracking()
            .Where(user => user.UserId == application.UserId)
            .Select(user => user.LoginIdentifier)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(recipient))
        {
            logger?.LogWarning("Provider application decision notification could not find applicant {ApplicationId}.", application.ApplicationId);
            return;
        }

        var subject = approved
            ? "Your ARAN service provider application was approved"
            : "Your ARAN service provider application was not approved";
        var body = approved
            ? "Your application has been approved. You can now log in to ARAN and complete provider activation."
            : $"Your application was not approved.{(string.IsNullOrWhiteSpace(reviewNotes) ? "" : $" Applicant-facing reason: {reviewNotes.Trim()}")}";

        try
        {
            await emailSender.SendEmailAsync(recipient, subject, body, cancellationToken);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception,
                "Provider application decision email failed after decision {ApplicationId} was saved.",
                application.ApplicationId);
        }
    }

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        // This service owns its transaction boundary. No SaveChanges call can flush another
        // module's staged work. Disposing an uncommitted transaction rolls back every step.
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Role application mutations require their own transaction boundary.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var result = await action();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private string Table(string name) => db.GetService<ISqlGenerationHelper>().DelimitIdentifier(name, "public");

    private Task<AdminRoleApplicationResponse> DetailAsync(Guid id, CancellationToken cancellationToken)
        => DetailCoreAsync(db.RoleApplications.Where(x => x.ApplicationId == id), cancellationToken);

    private static async Task<AdminRoleApplicationResponse> DetailCoreAsync(IQueryable<RoleApplication> query, CancellationToken cancellationToken)
        => await query.AsNoTracking().Select(Projection).SingleOrDefaultAsync(cancellationToken) ?? throw new RoleApplicationNotFoundException();

    private static async Task<RoleApplicationPage<AdminRoleApplicationResponse>> PageAsync(IQueryable<RoleApplication> source,
        RoleApplicationQuery query, CancellationToken cancellationToken)
    {
        Validate(query);
        if (query.RoleCode is not null) source = source.Where(x => x.Role.RoleCode == query.RoleCode);
        if (query.Status is not null)
        {
            var status = Enum.Parse<RoleApplicationStatus>(query.Status);
            source = source.Where(x => x.Status == status);
        }
        var count = await source.LongCountAsync(cancellationToken);
        var items = await source.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ApplicationId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).Select(Projection).ToArrayAsync(cancellationToken);
        return new(items, query.Page, query.PageSize, count);
    }

    private Guid Identity()
    {
        var subjects = httpContext.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty)
            throw new UnauthorizedAccessException("A valid authenticated subject is required.");
        return id;
    }

    private async Task<Guid> RequireAdminAsync(CancellationToken cancellationToken)
    {
        var id = Identity();
        if (!(await authorization.AuthorizeAsync(httpContext.HttpContext!.User, null, "SharedAdmin")).Succeeded)
            throw new UnauthorizedAccessException("Administrator authorization is required.");
        await RequireActiveAsync(id, cancellationToken);
        if (!await db.UserRoles.AnyAsync(x => x.UserId == id && x.Role.RoleCode == "admin" && x.Role.Scope == "shared", cancellationToken))
            throw new UnauthorizedAccessException("Current administrator eligibility is required.");
        return id;
    }

    private async Task RequireActiveAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", cancellationToken))
            throw new UnauthorizedAccessException("An existing active account is required.");
    }

    private async Task RequireUnassignedAsync(Guid user, Guid role, CancellationToken cancellationToken)
    {
        if (await db.UserRoles.AnyAsync(x => x.UserId == user && x.RoleId == role, cancellationToken))
            throw new RoleApplicationConflictException("The requested role is already assigned.");
    }

    private static bool Eligible(string role, string scope)
        => (role == "service_provider" && scope == "nearfix") || (role == "volunteer" && scope == "rescuelink");
    private static void RequireTransition(int count)
    {
        if (count != 1) throw new RoleApplicationConflictException("The application is no longer pending.");
    }
    private static void ValidateId(Guid id)
    {
        if (id == Guid.Empty) throw new ValidationException("Application ID must be a non-empty UUID.");
    }
    private static void Validate(object request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validator.ValidateObject(request, new ValidationContext(request), validateAllProperties: true);
    }
}

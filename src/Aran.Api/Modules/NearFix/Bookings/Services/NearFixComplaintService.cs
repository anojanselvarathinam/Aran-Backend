using System.Data;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

public sealed record ComplaintSubmitRequest(Guid IdempotencyKey, string Category, string Description,
    Guid? JobId, Guid? RelatedJobIssueId, Guid? RelatedRatingId);
public sealed record ComplaintDecisionRequest(string Reason, string UserResponse);
public sealed record ComplaintView(Guid ComplaintId, string ComplainantRole, string Category,
    string Description, Guid? JobId, Guid? RelatedJobIssueId, Guid? RelatedRatingId,
    string Status, string? FinalResponse, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
public sealed record ComplaintHistoryView(string? PreviousStatus, string NewStatus,
    string? UserResponse, DateTime CreatedAtUtc);
public sealed record ComplaintAdminHistoryView(Guid ActorUserId, string? PreviousStatus,
    string NewStatus, string? AdminReason, string? UserResponse, DateTime CreatedAtUtc);
public sealed record ComplaintAdminDetail(ComplaintView Complaint, Guid ComplainantUserId,
    ComplaintAdminHistoryView[] History, string? RelatedJobStatus,
    string? RelatedJobIssueCategory, string? RelatedRatingModerationStatus);
public sealed record ComplaintPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);

public sealed class NearFixComplaintService(AranDbContext db, IHttpContextAccessor context,
    TimeProvider clock, NotificationService notifications, AuditLogService audit)
{
    private sealed record Actor(Guid Id, bool Customer, bool Provider, bool Admin);

    private async Task<Actor> ActorAsync(CancellationToken ct)
    {
        var subjects = context.HttpContext?.User.Identities.Where(x => x.IsAuthenticated)
            .SelectMany(x => x.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id)
            || id == Guid.Empty || !await db.Users.AnyAsync(x => x.UserId == id && x.AccountStatus == "active", ct))
            throw new JobProblem(403, "Complaint access denied.");
        var roles = await db.UserRoles.AsNoTracking().Where(x => x.UserId == id)
            .Select(x => new { x.Role.RoleCode, x.Role.Scope }).ToArrayAsync(ct);
        return new(id, roles.Any(x => x.RoleCode == "normal_user" && x.Scope == "shared"),
            roles.Any(x => x.RoleCode == "service_provider" && x.Scope == "nearfix"),
            roles.Any(x => x.RoleCode == "admin" && x.Scope == "shared"));
    }

    private async Task<Actor> ParticipantAsync(CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        if (!actor.Customer && !actor.Provider) throw new JobProblem(403, "NearFix participant access required.");
        return actor;
    }

    private async Task<Actor> AdminAsync(CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        if (!actor.Admin) throw new JobProblem(403, "Admin access required.");
        return actor;
    }

    public async Task<ComplaintView> SubmitAsync(ComplaintSubmitRequest request, CancellationToken ct)
    {
        if (request.IdempotencyKey == Guid.Empty) throw new JobProblem(400, "Idempotency key is required.");
        if (!ComplaintCategories.Valid(request.Category)) throw new JobProblem(400, "Invalid complaint category.");
        var description = Clean(request.Description, 4000, "Complaint description");
        if (request.JobId == Guid.Empty || request.RelatedJobIssueId == Guid.Empty
            || request.RelatedRatingId == Guid.Empty)
            throw new JobProblem(400, "Related identifiers must be non-empty.");
        if (request.RelatedJobIssueId.HasValue && request.RelatedRatingId.HasValue
            || (request.RelatedJobIssueId.HasValue || request.RelatedRatingId.HasValue) && !request.JobId.HasValue)
            throw new JobProblem(400, "One related record requires a Job ID.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await ParticipantAsync(ct);
        var existing = await db.NearFixComplaints.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ComplainantUserId == actor.Id && x.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
        {
            if (existing.Category != request.Category || existing.Description != description
                || existing.JobId != request.JobId || existing.RelatedJobIssueId != request.RelatedJobIssueId
                || existing.RelatedRatingId != request.RelatedRatingId)
                throw new JobProblem(409, "Idempotency key was already used for a different complaint.");
            return ToView(existing);
        }
        string role;
        if (request.JobId is Guid jobId)
        {
            var job = await db.Jobs.AsNoTracking().Include(x => x.Booking)
                .ThenInclude(x => x.Provider).SingleOrDefaultAsync(x => x.JobId == jobId, ct)
                ?? throw new JobProblem(404, "Job not found.");
            role = actor.Customer && job.Booking.CustomerUserId == actor.Id
                ? ComplaintRoles.Customer : actor.Provider && job.Booking.Provider.UserId == actor.Id
                    ? ComplaintRoles.Provider : throw new JobProblem(404, "Job not found.");
            if (request.RelatedJobIssueId is Guid issueId
                && !await db.JobIssues.AnyAsync(x => x.IssueId == issueId && x.JobId == jobId
                    && x.ReportedByUserId == actor.Id, ct))
                throw new JobProblem(404, "Related job issue not found.");
            if (request.RelatedRatingId is Guid ratingId
                && !await db.JobRatings.AnyAsync(x => x.RatingId == ratingId && x.JobId == jobId
                    && x.ReportedByUserId == actor.Id, ct))
                throw new JobProblem(404, "Related rating report not found.");
        }
        else role = request.Category == ComplaintCategories.CommissionIssue
            ? ComplaintRoles.Provider : actor.Customer ? ComplaintRoles.Customer : ComplaintRoles.Provider;
        if (request.Category == ComplaintCategories.CommissionIssue
            && (!actor.Provider || role != ComplaintRoles.Provider))
            throw new JobProblem(403, "Commission complaints require the assigned provider role.");
        var now = clock.GetUtcNow().UtcDateTime;
        var complaint = new NearFixComplaint { ComplaintId = Guid.NewGuid(), ComplainantUserId = actor.Id,
            IdempotencyKey = request.IdempotencyKey, ComplainantRole = role,
            Category = request.Category, Description = description, JobId = request.JobId,
            RelatedJobIssueId = request.RelatedJobIssueId, RelatedRatingId = request.RelatedRatingId,
            CreatedAtUtc = now, UpdatedAtUtc = now };
        db.NearFixComplaints.Add(complaint);
        db.NearFixComplaintHistory.Add(new NearFixComplaintHistory { HistoryId = Guid.NewGuid(),
            ComplaintId = complaint.ComplaintId, ActorUserId = actor.Id,
            NewStatus = ComplaintStatuses.Pending, CreatedAtUtc = now });
        var admins = await db.UserRoles.AsNoTracking().Where(x => x.Role.RoleCode == "admin"
            && x.Role.Scope == "shared" && x.User.AccountStatus == "active")
            .Select(x => x.UserId).Distinct().ToArrayAsync(ct);
        foreach (var adminId in admins)
            notifications.Stage(new(adminId, NotificationType.NearFixComplaintSubmitted, complaint.ComplaintId), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToView(complaint);
    }

    public async Task<ComplaintPage<ComplaintView>> MyListAsync(int page, int pageSize, CancellationToken ct)
    {
        ValidatePage(page, pageSize);
        var actor = await ParticipantAsync(ct);
        var query = db.NearFixComplaints.AsNoTracking().Where(x => x.ComplainantUserId == actor.Id);
        var count = await query.LongCountAsync(ct);
        var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.ComplaintId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(rows.Select(ToView).ToArray(), page, pageSize, count);
    }

    public async Task<ComplaintView> MyReadAsync(Guid id, CancellationToken ct)
    {
        var actor = await ParticipantAsync(ct);
        var row = await db.NearFixComplaints.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ComplaintId == id && x.ComplainantUserId == actor.Id, ct)
            ?? throw new JobProblem(404, "Complaint not found.");
        return ToView(row);
    }

    public async Task<ComplaintHistoryView[]> MyHistoryAsync(Guid id, CancellationToken ct)
    {
        _ = await MyReadAsync(id, ct);
        var rows = await db.NearFixComplaintHistory.AsNoTracking().Where(x => x.ComplaintId == id)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.HistoryId).ToArrayAsync(ct);
        return rows.Select(x => new ComplaintHistoryView(x.PreviousStatus, x.NewStatus,
            x.UserResponse, x.CreatedAtUtc)).ToArray();
    }

    public async Task<ComplaintPage<ComplaintAdminDetail>> AdminListAsync(int page, int pageSize,
        string? status, string? category, string? role, CancellationToken ct)
    {
        _ = await AdminAsync(ct); ValidatePage(page, pageSize);
        if (status is not null && status is not (ComplaintStatuses.Pending or ComplaintStatuses.UnderReview
            or ComplaintStatuses.Resolved or ComplaintStatuses.Rejected)) throw new JobProblem(400, "Invalid status filter.");
        if (category is not null && !ComplaintCategories.Valid(category)) throw new JobProblem(400, "Invalid category filter.");
        if (role is not null && role is not (ComplaintRoles.Customer or ComplaintRoles.Provider))
            throw new JobProblem(400, "Invalid role filter.");
        var query = db.NearFixComplaints.AsNoTracking();
        if (status is not null) query = query.Where(x => x.Status == status);
        if (category is not null) query = query.Where(x => x.Category == category);
        if (role is not null) query = query.Where(x => x.ComplainantRole == role);
        var count = await query.LongCountAsync(ct);
        var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.ComplaintId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        var details = new List<ComplaintAdminDetail>();
        foreach (var row in rows) details.Add(await AdminDetailAsync(row, ct));
        return new(details, page, pageSize, count);
    }

    public async Task<ComplaintAdminDetail> AdminReadAsync(Guid id, CancellationToken ct)
    {
        _ = await AdminAsync(ct);
        var row = await db.NearFixComplaints.AsNoTracking().SingleOrDefaultAsync(x => x.ComplaintId == id, ct)
            ?? throw new JobProblem(404, "Complaint not found.");
        return await AdminDetailAsync(row, ct);
    }

    private async Task<ComplaintAdminDetail> AdminDetailAsync(NearFixComplaint row, CancellationToken ct)
    {
        var history = await db.NearFixComplaintHistory.AsNoTracking().Where(x => x.ComplaintId == row.ComplaintId)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.HistoryId)
            .Select(x => new ComplaintAdminHistoryView(x.ActorUserId, x.PreviousStatus,
                x.NewStatus, x.AdminReason, x.UserResponse, x.CreatedAtUtc)).ToArrayAsync(ct);
        var jobStatus = row.JobId is Guid jobId
            ? await db.Jobs.AsNoTracking().Where(x => x.JobId == jobId).Select(x => x.Status).SingleAsync(ct) : null;
        var issueCategory = row.RelatedJobIssueId is Guid issueId
            ? await db.JobIssues.AsNoTracking().Where(x => x.IssueId == issueId)
                .Select(x => x.Category).SingleAsync(ct) : null;
        var ratingStatus = row.RelatedRatingId is Guid ratingId
            ? await db.JobRatings.AsNoTracking().Where(x => x.RatingId == ratingId)
                .Select(x => x.ModerationStatus).SingleAsync(ct) : null;
        return new(ToView(row), row.ComplainantUserId, history, jobStatus, issueCategory, ratingStatus);
    }

    public async Task<ComplaintAdminDetail> TransitionAsync(Guid id, string next,
        ComplaintDecisionRequest? request, CancellationToken ct)
    {
        string? reason = null, response = null;
        if (next is ComplaintStatuses.Resolved or ComplaintStatuses.Rejected)
        {
            reason = Clean(request?.Reason, 2000, "Admin decision reason");
            response = Clean(request?.UserResponse, 2000, "User-facing response");
        }
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var admin = await AdminAsync(ct);
        var row = await db.NearFixComplaints.SingleOrDefaultAsync(x => x.ComplaintId == id, ct)
            ?? throw new JobProblem(404, "Complaint not found.");
        if (!(row.Status == ComplaintStatuses.Pending && next == ComplaintStatuses.UnderReview
            || row.Status == ComplaintStatuses.UnderReview && next is (ComplaintStatuses.Resolved or ComplaintStatuses.Rejected)))
            throw new JobProblem(409, "Invalid complaint status transition.");
        var prior = row.Status;
        var now = clock.GetUtcNow().UtcDateTime;
        row.Status = next;
        row.UpdatedAtUtc = now;
        row.FinalResponse = response;
        db.NearFixComplaintHistory.Add(new NearFixComplaintHistory { HistoryId = Guid.NewGuid(),
            ComplaintId = id, ActorUserId = admin.Id, PreviousStatus = prior, NewStatus = next,
            AdminReason = reason, UserResponse = response, CreatedAtUtc = now });
        audit.Stage(new(admin.Id, AuditModule.NearFix, AuditAction.StatusChanged,
            AuditEntityType.NearFixComplaint, id), ct);
        var type = next switch
        {
            ComplaintStatuses.UnderReview => NotificationType.NearFixComplaintUnderReview,
            ComplaintStatuses.Resolved => NotificationType.NearFixComplaintResolved,
            _ => NotificationType.NearFixComplaintRejected
        };
        notifications.Stage(new(row.ComplainantUserId, type, id), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await AdminReadAsync(id, ct);
    }

    private static ComplaintView ToView(NearFixComplaint x) => new(x.ComplaintId, x.ComplainantRole,
        x.Category, x.Description, x.JobId, x.RelatedJobIssueId, x.RelatedRatingId,
        x.Status, x.FinalResponse, x.CreatedAtUtc, x.UpdatedAtUtc);

    private static string Clean(string? value, int max, string label)
    {
        var clean = value?.Trim();
        if (clean is null || clean.Length < 3 || clean.Length > max)
            throw new JobProblem(400, $"{label} must be 3 to {max} characters.");
        return clean;
    }

    private static void ValidatePage(int page, int size)
    {
        if (page is < 1 or > 1_000_000 || size is < 1 or > 100)
            throw new JobProblem(400, "Invalid page or page size.");
    }
}

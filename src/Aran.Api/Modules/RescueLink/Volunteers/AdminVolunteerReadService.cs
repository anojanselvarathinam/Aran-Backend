using System.Linq.Expressions;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>
/// Read-only administrator monitoring of volunteer applications and volunteer collection tasks.
/// Never saves changes and never calls VolunteerTaskService reads, which release expired tasks as a side effect.
/// Volunteers keep choosing their own tasks; nothing here assigns, releases or cancels a task.
/// </summary>
public sealed class AdminVolunteerReadService(AranDbContext db, TimeProvider clock)
{
    /// <summary>Stage values produced by <see cref="VolunteerTaskService.StageOf"/> that can be filtered.</summary>
    public static readonly string[] Stages =
        ["Open", "Accepted", "ArrivedAtPickup", "Collected", "OnTheWay", "ArrivedAtDestination", "Delivered", "Cancelled"];

    private static readonly DeliveryStatus[] CompletedStatuses = [DeliveryStatus.Delivered, DeliveryStatus.PartiallyDelivered];

    // ---------------------------------------------------------------- volunteers

    public async Task<AdminVolunteerPage> GetVolunteersAsync(AdminVolunteerQuery query, CancellationToken ct = default)
    {
        var roleIds = VolunteerRoleIds();
        var applications = db.RoleApplications.AsNoTracking().Where(x => roleIds.Contains(x.RoleId));
        if (query.ApplicationStatus is not null)
        {
            var status = Enum.Parse<RoleApplicationStatus>(query.ApplicationStatus);
            applications = applications.Where(x => x.Status == status);
        }
        var totalCount = await applications.LongCountAsync(ct);
        var distinctVolunteers = await applications.Select(x => x.UserId).Distinct().LongCountAsync(ct);
        // Reason is read only to extract the two declared fields; it is never returned.
        var rows = await applications.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ApplicationId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(x => new { x.ApplicationId, x.UserId, x.Status, x.CreatedAt, x.ReviewedAt, x.Reason })
            .ToListAsync(ct);
        if (rows.Count == 0) return new([], query.Page, query.PageSize, totalCount, distinctVolunteers);

        var userIds = rows.Select(x => x.UserId).Distinct().ToList();
        var accounts = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.AccountStatus, DisplayName = x.Profile == null ? null : x.Profile.DisplayName })
            .ToDictionaryAsync(x => x.UserId, ct);
        var roleHolders = (await db.UserRoles.AsNoTracking()
            .Where(x => userIds.Contains(x.UserId) && roleIds.Contains(x.RoleId))
            .Select(x => x.UserId).ToListAsync(ct)).ToHashSet();
        var history = await db.RoleApplications.AsNoTracking()
            .Where(x => userIds.Contains(x.UserId) && roleIds.Contains(x.RoleId))
            .Select(x => new { x.UserId, x.ApplicationId, x.CreatedAt }).ToListAsync(ct);
        var latest = history.GroupBy(x => x.UserId).ToDictionary(g => g.Key,
            g => g.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ApplicationId).First().ApplicationId);
        var presence = await db.VolunteerPresence.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.IsOnline, x.LastSeenAtUtc }).ToDictionaryAsync(x => x.UserId, ct);
        var tasks = await (
            from a in db.DeliveryAssignments.AsNoTracking()
            where a.ActorType == DeliveryActorType.Volunteer && a.Status == DeliveryAssignmentStatus.Accepted
                && userIds.Contains(a.AssignedActorUserId)
            join d in VolunteerTasks() on a.DeliveryId equals d.Id
            select new { a.AssignedActorUserId, DeliveryId = d.Id, d.Status, d.UpdatedAtUtc }).ToListAsync(ct);

        var items = rows.Select(row =>
        {
            accounts.TryGetValue(row.UserId, out var account);
            presence.TryGetValue(row.UserId, out var online);
            var mine = tasks.Where(t => t.AssignedActorUserId == row.UserId).ToList();
            var active = mine.Where(t => VolunteerTaskService.ActiveStatuses.Contains(t.Status))
                .OrderByDescending(t => t.UpdatedAtUtc).Select(t => (Guid?)t.DeliveryId).FirstOrDefault();
            return new AdminVolunteerSummary(
                row.ApplicationId, row.UserId, account?.DisplayName, account?.AccountStatus, row.Status.ToString(),
                latest.TryGetValue(row.UserId, out var latestId) && latestId == row.ApplicationId,
                roleHolders.Contains(row.UserId), row.CreatedAt, row.ReviewedAt,
                VolunteerApplicationDetailsParser.Parse(row.Reason),
                online?.IsOnline ?? false, online?.LastSeenAtUtc, active,
                mine.Count(t => CompletedStatuses.Contains(t.Status)));
        }).ToList();
        return new(items, query.Page, query.PageSize, totalCount, distinctVolunteers);
    }

    // ---------------------------------------------------------------- tasks

    public async Task<AdminVolunteerTaskPage> GetTasksAsync(AdminVolunteerTaskQuery query, CancellationToken ct = default)
    {
        var tasks = VolunteerTasks();
        if (query.Stage is not null) tasks = tasks.Where(StageFilter(query.Stage));
        var totalCount = await tasks.LongCountAsync(ct);
        var rows = await tasks.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(x => new TaskRow(x.Id, x.Status, x.DonationId!.Value, x.ReliefRequestId!.Value, x.CreatedAtUtc,
                x.UpdatedAtUtc, x.PickupArrivedAtUtc, x.PickedUpAtUtc, x.DestinationArrivedAtUtc, x.CompletedAtUtc, x.Items.Count))
            .ToListAsync(ct);
        if (rows.Count == 0) return new([], query.Page, query.PageSize, totalCount);
        var context = await LoadContextAsync(rows, ct);
        return new(rows.Select(row => Summary(row, context)).ToList(), query.Page, query.PageSize, totalCount);
    }

    public async Task<AdminVolunteerTaskDetail?> GetTaskAsync(Guid id, CancellationToken ct = default)
    {
        var row = await VolunteerTasks().Where(x => x.Id == id)
            .Select(x => new TaskRow(x.Id, x.Status, x.DonationId!.Value, x.ReliefRequestId!.Value, x.CreatedAtUtc,
                x.UpdatedAtUtc, x.PickupArrivedAtUtc, x.PickedUpAtUtc, x.DestinationArrivedAtUtc, x.CompletedAtUtc, x.Items.Count))
            .SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var context = await LoadContextAsync([row], ct);
        var items = await db.DeliveryItems.AsNoTracking().Where(x => x.DeliveryId == id)
            .Select(x => new { x.Id, x.Name, x.Category, x.UnitOfMeasurement, x.PlannedQuantity, x.PickedUpQuantity })
            .ToListAsync(ct);
        var history = await db.DeliveryStatusHistory.AsNoTracking().Where(x => x.DeliveryId == id)
            .Select(x => new { x.PreviousStatus, x.NewStatus, x.Reason, x.ActorUserId, x.TimestampUtc })
            .ToListAsync(ct);
        var donor = await db.Donations.AsNoTracking().Where(x => x.Id == row.DonationId)
            .Select(x => (Guid?)x.DonorUserId).SingleOrDefaultAsync(ct);

        var confirmations = context.Confirmations.Where(c => c.DeliveryId == id).ToList();
        var latestByItem = confirmations.GroupBy(c => c.DeliveryItemId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.ConfirmedAtUtc).First());
        var assignments = context.Assignments.Where(a => a.DeliveryId == id).ToList();
        var volunteers = assignments.Select(a => a.AssignedActorUserId).ToHashSet();

        return new AdminVolunteerTaskDetail(
            Summary(row, context), row.UpdatedAtUtc, row.PickupArrivedAtUtc, row.DestinationArrivedAtUtc,
            items.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Id).Select(x =>
            {
                latestByItem.TryGetValue(x.Id, out var confirmation);
                return new AdminVolunteerTaskItem(x.Id, x.Name, x.Category.ToString(), x.UnitOfMeasurement,
                    x.PlannedQuantity, x.PickedUpQuantity, confirmation?.ConfirmedReceivedQuantity, confirmation?.MissingQuantity);
            }).ToList(),
            assignments.OrderBy(a => a.AssignedAtUtc).ThenBy(a => a.Id).Select(a => new AdminVolunteerTaskAssignment(
                a.Id, a.AssignedActorUserId, context.Names.GetValueOrDefault(a.AssignedActorUserId), a.Status.ToString(),
                a.Status == DeliveryAssignmentStatus.Accepted && VolunteerTaskService.ActiveStatuses.Contains(row.Status),
                a.AssignedAtUtc, a.RespondedAtUtc, a.RejectionReason)).ToList(),
            history.OrderBy(x => x.TimestampUtc).Select(x => new AdminVolunteerTaskEvent(
                x.PreviousStatus?.ToString(), x.NewStatus.ToString(), x.Reason,
                volunteers.Contains(x.ActorUserId) ? "Volunteer" : x.ActorUserId == donor ? "Donor" : "Other",
                x.TimestampUtc)).ToList(),
            Confirmation(confirmations));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Volunteer collection tasks only: donor-to-recipient deliveries created from a volunteer-collection donation
    /// that has no donor or hub-staff assignment. Other relief deliveries are excluded.
    /// </summary>
    private IQueryable<ReliefDelivery> VolunteerTasks() => db.ReliefDeliveries.AsNoTracking()
        .Where(x => x.RouteType == DeliveryRouteType.DonorToRecipient && x.DonationId != null && x.ReliefRequestId != null
            && !x.Assignments.Any(a => a.ActorType != DeliveryActorType.Volunteer)
            && db.Donations.Any(d => d.Id == x.DonationId && d.DeliveryMethod == DonationDeliveryMethod.VolunteerCollection));

    private IQueryable<Guid> VolunteerRoleIds() =>
        db.Roles.Where(x => x.RoleCode == "volunteer" && x.Scope == "rescuelink").Select(x => x.RoleId);

    /// <summary>Database filter for each stage, matching <see cref="VolunteerTaskService.StageOf"/>.</summary>
    public static Expression<Func<ReliefDelivery, bool>> StageFilter(string stage) => stage switch
    {
        "Open" => x => x.Status == DeliveryStatus.PendingAssignment,
        "Accepted" => x => x.Status == DeliveryStatus.Accepted && x.PickupArrivedAtUtc == null,
        "ArrivedAtPickup" => x => x.Status == DeliveryStatus.Accepted && x.PickupArrivedAtUtc != null,
        "Collected" => x => x.Status == DeliveryStatus.PickedUp,
        "OnTheWay" => x => x.Status == DeliveryStatus.InTransit && x.DestinationArrivedAtUtc == null,
        "ArrivedAtDestination" => x => x.Status == DeliveryStatus.InTransit && x.DestinationArrivedAtUtc != null,
        "Delivered" => x => x.Status == DeliveryStatus.Delivered || x.Status == DeliveryStatus.PartiallyDelivered,
        "Cancelled" => x => x.Status == DeliveryStatus.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    private sealed record TaskRow(Guid Id, DeliveryStatus Status, Guid DonationId, Guid ReliefRequestId, DateTime CreatedAtUtc,
        DateTime UpdatedAtUtc, DateTime? PickupArrivedAtUtc, DateTime? PickedUpAtUtc, DateTime? DestinationArrivedAtUtc,
        DateTime? CompletedAtUtc, int ItemCount);

    private sealed record ConfirmationRow(Guid DeliveryId, Guid DeliveryItemId, decimal ConfirmedReceivedQuantity,
        decimal MissingQuantity, DateTime ConfirmedAtUtc);

    private sealed record TaskContext(
        List<DeliveryAssignment> Assignments,
        List<ConfirmationRow> Confirmations,
        Dictionary<Guid, string> Names,
        Dictionary<Guid, string?> PickupAreas,
        Dictionary<Guid, string?> DropoffAreas);

    // One query per related table for the whole page (no per-row queries). Addresses are reduced to an area here.
    private async Task<TaskContext> LoadContextAsync(IReadOnlyCollection<TaskRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(x => x.Id).ToList();
        var donationIds = rows.Select(x => x.DonationId).Distinct().ToList();
        var needIds = rows.Select(x => x.ReliefRequestId).Distinct().ToList();
        var assignments = await db.DeliveryAssignments.AsNoTracking()
            .Where(a => ids.Contains(a.DeliveryId) && a.ActorType == DeliveryActorType.Volunteer).ToListAsync(ct);
        var confirmations = await db.DeliveryConfirmations.AsNoTracking().Where(c => ids.Contains(c.DeliveryId))
            .Select(c => new ConfirmationRow(c.DeliveryId, c.DeliveryItemId, c.ConfirmedReceivedQuantity, c.MissingQuantity, c.ConfirmedAtUtc))
            .ToListAsync(ct);
        var volunteerIds = assignments.Select(a => a.AssignedActorUserId).Distinct().ToList();
        var names = await db.UserProfiles.AsNoTracking().Where(x => volunteerIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.DisplayName, ct);
        var pickup = (await db.Donations.AsNoTracking().Where(x => donationIds.Contains(x.Id))
            .Select(x => new { x.Id, x.CollectionAddress }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => Area(x.CollectionAddress));
        var dropoff = (await db.ReliefRequests.AsNoTracking().Where(x => needIds.Contains(x.Id))
            .Select(x => new { x.Id, x.LocationDescription }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => Area(x.LocationDescription));
        return new(assignments, confirmations, names, pickup, dropoff);
    }

    private AdminVolunteerTaskSummary Summary(TaskRow row, TaskContext context)
    {
        var accepted = context.Assignments
            .Where(a => a.DeliveryId == row.Id && a.Status == DeliveryAssignmentStatus.Accepted)
            .OrderByDescending(a => a.AssignedAtUtc).FirstOrDefault();
        var collectBy = row.Status == DeliveryStatus.Accepted && accepted?.RespondedAtUtc is DateTime at
            ? at + VolunteerTaskService.CollectWindow : (DateTime?)null;
        var confirmation = Confirmation(context.Confirmations.Where(c => c.DeliveryId == row.Id).ToList());
        var stage = VolunteerTaskService.StageOf(new ReliefDelivery
        {
            Status = row.Status, PickupArrivedAtUtc = row.PickupArrivedAtUtc, DestinationArrivedAtUtc = row.DestinationArrivedAtUtc
        });
        return new AdminVolunteerTaskSummary(
            row.Id, VolunteerTaskService.TaskCode(row.Id), stage, row.Status == DeliveryStatus.PendingAssignment,
            row.DonationId, row.ReliefRequestId,
            context.PickupAreas.GetValueOrDefault(row.DonationId), context.DropoffAreas.GetValueOrDefault(row.ReliefRequestId),
            accepted?.AssignedActorUserId, accepted is null ? null : context.Names.GetValueOrDefault(accepted.AssignedActorUserId),
            row.CreatedAtUtc, accepted?.RespondedAtUtc, collectBy,
            collectBy is DateTime deadline && row.PickedUpAtUtc is null && clock.GetUtcNow().UtcDateTime > deadline,
            row.PickedUpAtUtc, CompletedStatuses.Contains(row.Status) ? row.CompletedAtUtc : null,
            row.ItemCount,
            row.Status == DeliveryStatus.PartiallyDelivered || confirmation.TotalMissingQuantity > 0,
            confirmation.Status);
    }

    // Receiver confirmation comes only from stored DeliveryConfirmation rows, never from acceptance or pickup.
    private static AdminReceiverConfirmationSummary Confirmation(IReadOnlyCollection<ConfirmationRow> rows)
    {
        if (rows.Count == 0) return new("NotConfirmed", null, 0, 0m, 0m);
        var latest = rows.GroupBy(c => c.DeliveryItemId).Select(g => g.OrderByDescending(c => c.ConfirmedAtUtc).First()).ToList();
        var missing = latest.Sum(c => c.MissingQuantity);
        return new(missing > 0 ? "PartiallyConfirmed" : "Confirmed", latest.Max(c => c.ConfirmedAtUtc), latest.Count,
            latest.Sum(c => c.ConfirmedReceivedQuantity), missing);
    }

    private static string? Area(string? address) =>
        string.IsNullOrWhiteSpace(address) ? null : VolunteerTaskService.AreaOf(address);
}

using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aran.Api.Configuration;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.RescueLink.Volunteers;

/// <summary>
/// Volunteer pickup-and-deliver tasks built on relief deliveries (route DonorToRecipient).
/// A donation given to an approved relief need with volunteer collection becomes an open task.
/// The volunteer holds the single active assignment; the donor and recipient prove themselves
/// through the donation owner and relief request owner, and hand over 6-digit codes.
/// </summary>
public sealed class VolunteerTaskService(
    AranDbContext db,
    TimeProvider clock,
    IOptions<OtpOptions> otpOptions,
    INotificationWriter? notifications = null)
{
    public static readonly TimeSpan CollectWindow = TimeSpan.FromHours(2);
    public const double GeofenceMeters = 100;
    public const double NearbyRadiusKm = 100;
    public const int MaxCodeAttempts = 5;
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(1); // recipient delivery code valid for 1 hour
    private static readonly TimeSpan CodeReissueCooldown = TimeSpan.FromSeconds(60);

    private static readonly DeliveryStatus[] ActiveStatuses =
        [DeliveryStatus.Accepted, DeliveryStatus.PickedUp, DeliveryStatus.InTransit, DeliveryStatus.AwaitingConfirmation];

    // ---------------------------------------------------------------- relief needs & task creation

    /// <summary>Approved relief needs a donor can give to. Owner identity and exact location stay private.</summary>
    public async Task<IReadOnlyList<ReliefNeedResponse>> GetReliefNeedsAsync(CancellationToken ct = default)
    {
        var rows = await db.ReliefRequests.AsNoTracking().Include(x => x.Items)
            .Where(x => x.OwnerId != null
                && (x.Status == ReliefRequestStatus.Approved || x.Status == ReliefRequestStatus.PartiallyFulfilled))
            .ToListAsync(ct);
        return rows.OrderByDescending(x => x.Urgency).ThenBy(x => x.CreatedAt).Take(100).Select(x => new ReliefNeedResponse(
            x.Id, AreaOf(x.LocationDescription), x.Urgency.ToString(), x.AffectedPersonCount, x.CreatedAt,
            x.Items.Select(i => new ReliefNeedItem(i.Category, i.ItemName, i.Unit, i.Quantity)).ToList())).ToList();
    }

    /// <summary>Throws when a donation names a relief need that cannot receive donations.</summary>
    public async Task ValidateReliefNeedAsync(Guid? reliefRequestId, CancellationToken ct = default)
    {
        if (reliefRequestId is not Guid id) return;
        var need = await db.ReliefRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new ValidationException("The selected relief need was not found.");
        if (need.OwnerId is null
            || need.Status is not (ReliefRequestStatus.Approved or ReliefRequestStatus.PartiallyFulfilled))
            throw new ValidationException("The selected relief need is not accepting donations.");
    }

    /// <summary>Creates the open volunteer task for a volunteer-collection donation given to a relief need.</summary>
    public async Task<Guid?> CreateTaskForDonationAsync(Guid donationId, CancellationToken ct = default)
    {
        var donation = await db.Donations.Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == donationId, ct);
        if (donation is null || donation.DeliveryMethod != DonationDeliveryMethod.VolunteerCollection
            || donation.ReliefRequestId is null || donation.CollectionLatitude is null || donation.CollectionLongitude is null
            || donation.Items.Count == 0)
            return null;
        if (await db.ReliefDeliveries.AnyAsync(x => x.DonationId == donationId && x.Status != DeliveryStatus.Cancelled, ct))
            return null;

        var now = Now();
        var delivery = new ReliefDelivery
        {
            Id = Guid.NewGuid(),
            RouteType = DeliveryRouteType.DonorToRecipient,
            DonationId = donation.Id,
            ReliefRequestId = donation.ReliefRequestId,
            Status = DeliveryStatus.PendingAssignment,
            CreatedByActorUserId = donation.DonorUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        foreach (var item in donation.Items)
            delivery.Items.Add(new DeliveryItem
            {
                Id = Guid.NewGuid(), DeliveryId = delivery.Id, DonationItemId = item.Id, Name = item.Name,
                Category = item.Category, UnitOfMeasurement = item.UnitOfMeasurement, PlannedQuantity = item.Quantity
            });
        delivery.StatusHistory.Add(History(delivery.Id, null, DeliveryStatus.PendingAssignment, donation.DonorUserId, now, "task_opened"));
        db.ReliefDeliveries.Add(delivery);
        await db.SaveChangesAsync(ct);
        return delivery.Id;
    }

    // ---------------------------------------------------------------- presence

    public async Task<VolunteerPresenceResponse> GetPresenceAsync(Guid volunteer, CancellationToken ct = default)
    {
        var presence = await db.VolunteerPresence.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == volunteer, ct);
        return presence is null
            ? new VolunteerPresenceResponse(false, null, null, null, null)
            : ToPresence(presence);
    }

    public async Task<VolunteerPresenceResponse> SetPresenceAsync(Guid volunteer, VolunteerPresenceRequest request, CancellationToken ct = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (request.Latitude.HasValue != request.Longitude.HasValue)
            throw new ValidationException("Latitude and longitude must be supplied together.");
        var now = Now();
        var presence = await db.VolunteerPresence.SingleOrDefaultAsync(x => x.UserId == volunteer, ct);
        if (presence is null)
        {
            presence = new VolunteerPresence { UserId = volunteer };
            db.VolunteerPresence.Add(presence);
        }
        var goingOnline = request.IsOnline == true;
        if (goingOnline && !presence.IsOnline) presence.OnlineSinceUtc = now;
        if (!goingOnline) presence.OnlineSinceUtc = null;
        presence.IsOnline = goingOnline;
        if (request.Latitude.HasValue)
        {
            presence.Latitude = request.Latitude;
            presence.Longitude = request.Longitude;
        }
        presence.LastSeenAtUtc = now;
        presence.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);
        return ToPresence(presence);
    }

    // ---------------------------------------------------------------- task queries

    public async Task<IReadOnlyList<VolunteerTaskResponse>> GetOpenTasksAsync(
        Guid volunteer, double? latitude, double? longitude, CancellationToken ct = default)
    {
        await ReleaseExpiredAsync(ct);
        var presence = await db.VolunteerPresence.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == volunteer, ct);
        if (presence is not { IsOnline: true })
            throw new InvalidOperationException("Go online to see tasks near you.");
        var myLat = latitude ?? presence.Latitude;
        var myLng = longitude ?? presence.Longitude;

        var deliveries = await TaskQuery().AsNoTracking()
            .Where(x => x.Status == DeliveryStatus.PendingAssignment)
            .OrderByDescending(x => x.CreatedAtUtc).Take(200).ToListAsync(ct);
        var context = await LoadContextAsync(deliveries, ct);
        var tasks = deliveries
            .Select(d => Map(d, context, volunteer, myLat, myLng, null))
            .Where(t => t.DistanceFromMeKm is null || t.DistanceFromMeKm <= NearbyRadiusKm)
            .OrderBy(t => t.DistanceFromMeKm ?? double.MaxValue)
            .Take(50)
            .ToList();
        return tasks;
    }

    public async Task<VolunteerMyTasksResponse> GetMyTasksAsync(Guid volunteer, CancellationToken ct = default)
    {
        await ReleaseExpiredAsync(ct);
        var deliveries = await TaskQuery().AsNoTracking()
            .Where(x => x.Assignments.Any(a => a.ActorType == DeliveryActorType.Volunteer && a.AssignedActorUserId == volunteer))
            .OrderByDescending(x => x.UpdatedAtUtc).Take(200).ToListAsync(ct);
        var context = await LoadContextAsync(deliveries, ct);
        var active = new List<VolunteerTaskResponse>();
        var completed = new List<VolunteerTaskResponse>();
        var cancelled = new List<VolunteerTaskResponse>();
        foreach (var delivery in deliveries)
        {
            var mine = delivery.Assignments
                .Where(a => a.ActorType == DeliveryActorType.Volunteer && a.AssignedActorUserId == volunteer)
                .OrderByDescending(a => a.AssignedAtUtc).First();
            if (mine.Status == DeliveryAssignmentStatus.Accepted && delivery.Status == DeliveryStatus.Delivered)
                completed.Add(Map(delivery, context, volunteer, null, null, null));
            else if (mine.Status == DeliveryAssignmentStatus.Accepted && ActiveStatuses.Contains(delivery.Status))
                active.Add(Map(delivery, context, volunteer, null, null, null));
            else if (mine.Status == DeliveryAssignmentStatus.Cancelled || delivery.Status == DeliveryStatus.Cancelled)
                cancelled.Add(Map(delivery, context, volunteer, null, null,
                    mine.RejectionReason ?? "Cancelled by admin."));
        }
        return new VolunteerMyTasksResponse(active, completed, cancelled);
    }

    public async Task<VolunteerTaskResponse> GetTaskAsync(Guid volunteer, Guid taskId, CancellationToken ct = default)
    {
        await ReleaseExpiredAsync(ct);
        var delivery = await TaskQuery().AsNoTracking().SingleOrDefaultAsync(x => x.Id == taskId, ct)
            ?? throw new KeyNotFoundException("Task was not found.");
        var assigned = IsAssigned(delivery, volunteer);
        if (!assigned && delivery.Status != DeliveryStatus.PendingAssignment)
            throw new InvalidOperationException("This task was just taken.");
        var presence = await db.VolunteerPresence.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == volunteer, ct);
        var context = await LoadContextAsync([delivery], ct);
        return Map(delivery, context, volunteer, presence?.Latitude, presence?.Longitude, null);
    }

    // ---------------------------------------------------------------- task actions

    public async Task<VolunteerTaskResponse> AcceptAsync(Guid volunteer, Guid taskId, CancellationToken ct = default)
    {
        await ReleaseExpiredAsync(ct);
        var presence = await db.VolunteerPresence.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == volunteer, ct);
        if (presence is not { IsOnline: true })
            throw new InvalidOperationException("Go online before accepting a task.");
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var hasActive = await db.ReliefDeliveries.AnyAsync(x =>
                ActiveStatuses.Contains(x.Status)
                && x.Assignments.Any(a => a.ActorType == DeliveryActorType.Volunteer
                    && a.AssignedActorUserId == volunteer && a.Status == DeliveryAssignmentStatus.Accepted), ct);
            if (hasActive)
                throw new InvalidOperationException("Finish your active task before accepting another one.");
            var delivery = await db.ReliefDeliveries.Include(x => x.Assignments)
                .SingleOrDefaultAsync(x => x.Id == taskId && x.RouteType == DeliveryRouteType.DonorToRecipient, ct)
                ?? throw new KeyNotFoundException("Task was not found.");
            if (delivery.Status != DeliveryStatus.PendingAssignment)
                throw new InvalidOperationException("This task was just taken.");
            var now = NextAfter(delivery.UpdatedAtUtc);
            db.DeliveryAssignments.Add(new DeliveryAssignment
            {
                Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = volunteer,
                ActorType = DeliveryActorType.Volunteer, AssignedByUserId = volunteer,
                Status = DeliveryAssignmentStatus.Accepted, AssignedAtUtc = now, RespondedAtUtc = now
            });
            Transition(delivery, DeliveryStatus.Accepted, volunteer, now, "task_accepted");
            await NotifyDonorAsync(delivery, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (IsConcurrencyFailure(ex))
        {
            throw new InvalidOperationException("This task was just taken.");
        }
        db.ChangeTracker.Clear();
        return await GetTaskAsync(volunteer, taskId, ct);
    }

    public async Task<VolunteerTaskResponse> ReleaseAsync(Guid volunteer, Guid taskId, CancellationToken ct = default)
    {
        var delivery = await RequireMyTaskAsync(volunteer, taskId, ct);
        if (delivery.Status != DeliveryStatus.Accepted)
            throw new InvalidOperationException("A task can only be given up before pickup.");
        var assignment = MyAssignment(delivery, volunteer)!;
        ReleaseInternal(delivery, assignment, "Released by volunteer.", volunteer, NextAfter(delivery.UpdatedAtUtc));
        await ConsumeCredentialsAsync(delivery.Id, "pickup", ct);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var reloaded = await TaskQuery().AsNoTracking().SingleAsync(x => x.Id == taskId, ct);
        var context = await LoadContextAsync([reloaded], ct);
        return Map(reloaded, context, volunteer, null, null, "Released by volunteer.");
    }

    public async Task<VolunteerTaskResponse> ArrivedAtPickupAsync(Guid volunteer, Guid taskId, VolunteerLocationRequest location, CancellationToken ct = default)
    {
        Validator.ValidateObject(location, new ValidationContext(location), true);
        var delivery = await RequireMyTaskAsync(volunteer, taskId, ct);
        if (delivery.Status != DeliveryStatus.Accepted)
            throw new InvalidOperationException("Arrival at pickup is only recorded before collection.");
        if (delivery.PickupArrivedAtUtc is null)
        {
            var donation = await db.Donations.AsNoTracking().SingleAsync(x => x.Id == delivery.DonationId, ct);
            RequireWithinGeofence(location, (double?)donation.CollectionLatitude, (double?)donation.CollectionLongitude, "pickup point");
            delivery.PickupArrivedAtUtc = NextAfter(delivery.UpdatedAtUtc);
            delivery.UpdatedAtUtc = delivery.PickupArrivedAtUtc.Value;
            await db.SaveChangesAsync(ct);
        }
        db.ChangeTracker.Clear();
        return await GetTaskAsync(volunteer, taskId, ct);
    }

    public async Task<VolunteerTaskResponse> StartDeliveryAsync(Guid volunteer, Guid taskId, CancellationToken ct = default)
    {
        var delivery = await RequireMyTaskAsync(volunteer, taskId, ct);
        if (delivery.Status == DeliveryStatus.PickedUp)
        {
            Transition(delivery, DeliveryStatus.InTransit, volunteer, NextAfter(delivery.UpdatedAtUtc), "delivery_started");
            await NotifyRecipientAsync(delivery, ct);
            await db.SaveChangesAsync(ct);
        }
        else if (delivery.Status != DeliveryStatus.InTransit)
            throw new InvalidOperationException("Delivery starts after the donor's pickup code is verified.");
        db.ChangeTracker.Clear();
        return await GetTaskAsync(volunteer, taskId, ct);
    }

    public async Task<VolunteerTaskResponse> ArrivedAtDestinationAsync(Guid volunteer, Guid taskId, VolunteerLocationRequest location, CancellationToken ct = default)
    {
        Validator.ValidateObject(location, new ValidationContext(location), true);
        var delivery = await RequireMyTaskAsync(volunteer, taskId, ct);
        if (delivery.Status != DeliveryStatus.InTransit)
            throw new InvalidOperationException("Start the delivery before arriving at the destination.");
        if (delivery.DestinationArrivedAtUtc is null)
        {
            // Demo: destination geofence disabled, arrival is accepted from anywhere.
            // var need = await db.ReliefRequests.AsNoTracking().SingleAsync(x => x.Id == delivery.ReliefRequestId, ct);
            // RequireWithinGeofence(location, need.Latitude, need.Longitude, "destination");
            delivery.DestinationArrivedAtUtc = NextAfter(delivery.UpdatedAtUtc);
            delivery.UpdatedAtUtc = delivery.DestinationArrivedAtUtc.Value;
            await NotifyRecipientAsync(delivery, ct);
            await db.SaveChangesAsync(ct);
        }
        db.ChangeTracker.Clear();
        return await GetTaskAsync(volunteer, taskId, ct);
    }

    public async Task<VolunteerTaskResponse> DeliverAsync(Guid volunteer, Guid taskId, VolunteerDeliverRequest request, CancellationToken ct = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var delivery = await db.ReliefDeliveries.Include(x => x.Assignments).Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == taskId && x.RouteType == DeliveryRouteType.DonorToRecipient, ct)
            ?? throw new KeyNotFoundException("Task was not found.");
        var assignment = MyAssignment(delivery, volunteer)
            ?? throw new UnauthorizedAccessException("This task is not assigned to you.");
        if (delivery.Status == DeliveryStatus.Delivered)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await GetTaskAsync(volunteer, taskId, ct); // idempotent retry after a successful sync
        }
        if (delivery.Status != DeliveryStatus.InTransit || delivery.DestinationArrivedAtUtc is null)
            throw new InvalidOperationException("Arrive at the destination before confirming delivery.");

        var now = NextAfter(delivery.UpdatedAtUtc);
        var credential = await db.PickupCredentials
            .Where(x => x.DeliveryId == delivery.Id && x.Purpose == "delivery" && x.ConsumedAtUtc == null)
            .OrderByDescending(x => x.IssuedAtUtc).FirstOrDefaultAsync(ct)
            ?? throw new ValidationException("Ask the recipient to open their request and show the delivery code.");
        if (now >= credential.ExpiresAtUtc)
            throw new ValidationException("The delivery code has expired. Ask the recipient for a new code.");
        if (credential.FailedAttempts >= MaxCodeAttempts)
            throw new ValidationException("The delivery code is locked after failed attempts. Ask the recipient for a new code.");
        if (!CryptographicOperations.FixedTimeEquals(ComputeHash(delivery.Id, "delivery-otp", request.Code.Trim()), credential.OtpHash))
        {
            credential.FailedAttempts++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            var left = MaxCodeAttempts - credential.FailedAttempts;
            throw new ValidationException(left > 0
                ? $"Incorrect code. {left} {(left == 1 ? "try" : "tries")} left."
                : "Incorrect code. The code is now locked; ask the recipient for a new code.");
        }

        var reference = string.IsNullOrWhiteSpace(request.ClientRequestId) ? Guid.NewGuid().ToString("D") : request.ClientRequestId.Trim();
        var referenceKey = SHA256.HashData(Encoding.UTF8.GetBytes(reference));
        var requested = (request.Items ?? []).Where(x => x.DeliveryItemId.HasValue)
            .GroupBy(x => x.DeliveryItemId!.Value).ToDictionary(g => g.Key, g => g.Last().Quantity);
        var anyMissing = false;
        foreach (var item in delivery.Items)
        {
            var collected = item.PickedUpQuantity > 0 ? item.PickedUpQuantity : item.PlannedQuantity;
            if (item.PickedUpQuantity == 0) item.PickedUpQuantity = collected;
            var deliveredQty = requested.TryGetValue(item.Id, out var q) ? q : collected;
            if (deliveredQty < 0 || deliveredQty > collected)
                throw new ValidationException("Delivered quantity cannot exceed the collected quantity.");
            anyMissing |= deliveredQty < collected;
            item.ConfirmedReceivedQuantity = deliveredQty;
            db.DeliveryConfirmations.Add(new DeliveryConfirmation
            {
                Id = Guid.NewGuid(), DeliveryId = delivery.Id, DeliveryItemId = item.Id,
                ConfirmedReceivedQuantity = deliveredQty, MissingQuantity = collected - deliveredQty,
                ConfirmingActorUserId = credential.IssuedToUserId,
                ConfirmationOperationReference = reference, ConfirmationOperationReferenceKey = referenceKey,
                ConfirmedAtUtc = now
            });
        }
        credential.ConsumedAtUtc = now;
        delivery.CompletedAtUtc = now;
        // Missing quantities are kept on the confirmation rows; the task itself is complete for the volunteer.
        Transition(delivery, DeliveryStatus.Delivered, volunteer, now,
            anyMissing ? "delivery_confirmed_partial" : "delivery_confirmed");

        var donation = await db.Donations.SingleAsync(x => x.Id == delivery.DonationId, ct);
        var previous = donation.Status;
        donation.Status = anyMissing ? DonationStatus.PartiallyReceived : DonationStatus.Received;
        donation.UpdatedAtUtc = now > donation.UpdatedAtUtc ? now : donation.UpdatedAtUtc.AddMilliseconds(1);
        db.DonationStatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = previous, NewStatus = donation.Status,
            ActorUserId = volunteer, Reason = "Delivered by volunteer", TimestampUtc = donation.UpdatedAtUtc
        });
        Stage(donation.DonorUserId, delivery.Id);
        Stage(credential.IssuedToUserId, delivery.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return await GetTaskAsync(volunteer, taskId, ct);
    }

    // ---------------------------------------------------------------- donor & recipient side

    /// <summary>Volunteer task linked to a donor's donation (for the donor's pickup screen).</summary>
    public async Task<RecipientDeliveryStatusResponse?> GetDonationTaskAsync(Guid donor, Guid donationId, CancellationToken ct = default)
    {
        var donation = await db.Donations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == donationId, ct)
            ?? throw new KeyNotFoundException("Donation was not found.");
        if (donation.DonorUserId != donor) throw new UnauthorizedAccessException("Only the donor can view this task.");
        var delivery = await TaskQuery().AsNoTracking().Where(x => x.DonationId == donationId)
            .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        return delivery is null ? null : await ToStatusAsync(delivery, ct);
    }

    public async Task<RecipientDeliveryStatusResponse?> GetRecipientDeliveryAsync(Guid recipient, Guid reliefRequestId, CancellationToken ct = default)
    {
        await RequireRequestOwnerAsync(recipient, reliefRequestId, ct);
        var delivery = await TaskQuery().AsNoTracking()
            .Where(x => x.ReliefRequestId == reliefRequestId && x.Status != DeliveryStatus.Cancelled)
            .OrderBy(x => x.Status == DeliveryStatus.Delivered).ThenByDescending(x => x.UpdatedAtUtc)
            .FirstOrDefaultAsync(ct);
        return delivery is null ? null : await ToStatusAsync(delivery, ct);
    }

    /// <summary>Issues the recipient's 6-digit delivery code while a volunteer is on the way.</summary>
    public async Task<RecipientDeliveryCodeResponse> IssueDeliveryCodeAsync(Guid recipient, Guid reliefRequestId, CancellationToken ct = default)
    {
        await RequireRequestOwnerAsync(recipient, reliefRequestId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var delivery = await db.ReliefDeliveries.Include(x => x.Assignments)
            .Where(x => x.ReliefRequestId == reliefRequestId && x.RouteType == DeliveryRouteType.DonorToRecipient
                && x.Status == DeliveryStatus.InTransit)
            .OrderByDescending(x => x.UpdatedAtUtc).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("A delivery code is available once a volunteer is on the way.");
        var assignment = delivery.Assignments.Single(a => a.ActorType == DeliveryActorType.Volunteer
            && a.Status == DeliveryAssignmentStatus.Accepted);
        var now = Now();
        var active = await db.PickupCredentials
            .Where(x => x.DeliveryId == delivery.Id && x.Purpose == "delivery" && x.ConsumedAtUtc == null).ToListAsync(ct);
        if (active.Any(x => now < x.ReissueAvailableAtUtc))
            throw new InvalidOperationException("Please wait a minute before requesting a new code.");
        foreach (var previous in active) previous.ConsumedAtUtc = now;
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var expires = now.Add(CodeLifetime);
        db.PickupCredentials.Add(new PickupCredential
        {
            DeliveryId = delivery.Id, DonationId = delivery.DonationId!.Value, AssignmentId = assignment.Id,
            IssuedToUserId = recipient, Purpose = "delivery", IssuedAtUtc = now, ExpiresAtUtc = expires,
            ReissueAvailableAtUtc = now.Add(CodeReissueCooldown),
            QrHash = ComputeHash(delivery.Id, "delivery-qr", Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),
            OtpHash = ComputeHash(delivery.Id, "delivery-otp", code)
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new RecipientDeliveryCodeResponse(delivery.Id, code, expires);
    }

    // ---------------------------------------------------------------- helpers

    private IQueryable<ReliefDelivery> TaskQuery() => db.ReliefDeliveries
        .Include(x => x.Items).Include(x => x.Assignments)
        .Where(x => x.RouteType == DeliveryRouteType.DonorToRecipient && x.DonationId != null && x.ReliefRequestId != null);

    private async Task<ReliefDelivery> RequireMyTaskAsync(Guid volunteer, Guid taskId, CancellationToken ct)
    {
        await ReleaseExpiredAsync(ct);
        var delivery = await db.ReliefDeliveries.Include(x => x.Assignments).Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == taskId && x.RouteType == DeliveryRouteType.DonorToRecipient, ct)
            ?? throw new KeyNotFoundException("Task was not found.");
        if (MyAssignment(delivery, volunteer) is null)
            throw new UnauthorizedAccessException("This task is not assigned to you.");
        return delivery;
    }

    private static DeliveryAssignment? MyAssignment(ReliefDelivery delivery, Guid volunteer) =>
        delivery.Assignments.SingleOrDefault(a => a.ActorType == DeliveryActorType.Volunteer
            && a.AssignedActorUserId == volunteer && a.Status == DeliveryAssignmentStatus.Accepted);

    private static bool IsAssigned(ReliefDelivery delivery, Guid volunteer) => MyAssignment(delivery, volunteer) is not null;

    /// <summary>Releases tasks that were accepted but not collected within the collect window.</summary>
    public async Task<int> ReleaseExpiredAsync(CancellationToken ct = default)
    {
        var cutoff = Now() - CollectWindow;
        var expired = await db.ReliefDeliveries.Include(x => x.Assignments)
            .Where(x => x.RouteType == DeliveryRouteType.DonorToRecipient && x.Status == DeliveryStatus.Accepted
                && x.PickedUpAtUtc == null
                && x.Assignments.Any(a => a.ActorType == DeliveryActorType.Volunteer
                    && a.Status == DeliveryAssignmentStatus.Accepted && a.RespondedAtUtc < cutoff))
            .ToListAsync(ct);
        if (expired.Count == 0) return 0;
        foreach (var delivery in expired)
        {
            var assignment = delivery.Assignments.First(a => a.ActorType == DeliveryActorType.Volunteer
                && a.Status == DeliveryAssignmentStatus.Accepted);
            ReleaseInternal(delivery, assignment, "Released: not collected within 2 hours.",
                assignment.AssignedActorUserId, NextAfter(delivery.UpdatedAtUtc));
            await ConsumeCredentialsAsync(delivery.Id, "pickup", ct);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (IsConcurrencyFailure(ex)) { db.ChangeTracker.Clear(); return 0; }
        db.ChangeTracker.Clear();
        return expired.Count;
    }

    private void ReleaseInternal(ReliefDelivery delivery, DeliveryAssignment assignment, string reason, Guid actor, DateTime now)
    {
        assignment.Status = DeliveryAssignmentStatus.Cancelled;
        assignment.RejectionReason = reason;
        delivery.PickupArrivedAtUtc = null;
        Transition(delivery, DeliveryStatus.PendingAssignment, actor, now, "task_released");
    }

    private async Task ConsumeCredentialsAsync(Guid deliveryId, string purpose, CancellationToken ct)
    {
        var now = Now();
        foreach (var credential in await db.PickupCredentials
            .Where(x => x.DeliveryId == deliveryId && x.Purpose == purpose && x.ConsumedAtUtc == null).ToListAsync(ct))
            credential.ConsumedAtUtc = now;
    }

    private void Transition(ReliefDelivery delivery, DeliveryStatus next, Guid actor, DateTime now, string reason)
    {
        var history = History(delivery.Id, delivery.Status, next, actor, now, reason);
        delivery.Status = next;
        delivery.UpdatedAtUtc = now;
        db.DeliveryStatusHistory.Add(history);
    }

    private static DeliveryStatusHistory History(Guid deliveryId, DeliveryStatus? previous, DeliveryStatus next, Guid actor, DateTime now, string reason) =>
        new() { Id = Guid.NewGuid(), DeliveryId = deliveryId, PreviousStatus = previous, NewStatus = next, ActorUserId = actor, Reason = reason, TimestampUtc = now };

    private async Task RequireRequestOwnerAsync(Guid user, Guid reliefRequestId, CancellationToken ct)
    {
        var owner = await db.ReliefRequests.AsNoTracking().Where(x => x.Id == reliefRequestId)
            .Select(x => x.OwnerId).SingleOrDefaultAsync(ct);
        if (owner is null || !Guid.TryParse(owner, out var ownerId) || ownerId != user)
            throw new UnauthorizedAccessException("Only the person who requested help can do this.");
    }

    private static void RequireWithinGeofence(VolunteerLocationRequest location, double? targetLat, double? targetLng, string label)
    {
        if (targetLat is null || targetLng is null) return; // no recorded coordinates: cannot enforce
        var meters = DistanceKm(location.Latitude!.Value, location.Longitude!.Value, targetLat.Value, targetLng.Value) * 1000;
        if (meters > GeofenceMeters)
            throw new InvalidOperationException($"You need to be within {GeofenceMeters:0} m of the {label} (now about {Math.Round(meters):0} m away).");
    }

    private async Task<RecipientDeliveryStatusResponse> ToStatusAsync(ReliefDelivery delivery, CancellationToken ct)
    {
        var volunteerId = delivery.Assignments
            .Where(a => a.ActorType == DeliveryActorType.Volunteer && a.Status == DeliveryAssignmentStatus.Accepted)
            .Select(a => (Guid?)a.AssignedActorUserId).FirstOrDefault();
        string? firstName = null;
        if (volunteerId is Guid id)
        {
            var name = await db.UserProfiles.AsNoTracking().Where(x => x.UserId == id).Select(x => x.DisplayName).SingleOrDefaultAsync(ct);
            firstName = name?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        return new RecipientDeliveryStatusResponse(delivery.Id, StageOf(delivery), firstName,
            delivery.PickedUpAtUtc, delivery.DestinationArrivedAtUtc, delivery.CompletedAtUtc, Items(delivery));
    }

    private sealed record TaskContext(
        Dictionary<Guid, Donation> Donations,
        Dictionary<Guid, ReliefRequest> Needs,
        Dictionary<Guid, (string Name, string? Phone)> Recipients);

    private async Task<TaskContext> LoadContextAsync(IReadOnlyCollection<ReliefDelivery> deliveries, CancellationToken ct)
    {
        var donationIds = deliveries.Select(x => x.DonationId!.Value).Distinct().ToList();
        var needIds = deliveries.Select(x => x.ReliefRequestId!.Value).Distinct().ToList();
        var donationRows = await db.Donations.AsNoTracking().Where(x => donationIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var needRows = await db.ReliefRequests.AsNoTracking().Where(x => needIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var ownerIds = needRows.Values.Select(x => Guid.TryParse(x.OwnerId, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty).Distinct().ToList();
        var recipients = await db.UserProfiles.AsNoTracking().Where(x => ownerIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => (x.DisplayName, x.MobileNumber), ct);
        return new TaskContext(donationRows, needRows, recipients);
    }

    private static VolunteerTaskResponse Map(ReliefDelivery delivery, TaskContext context, Guid volunteer,
        double? myLat, double? myLng, string? cancellationReason)
    {
        context.Donations.TryGetValue(delivery.DonationId!.Value, out var donation);
        context.Needs.TryGetValue(delivery.ReliefRequestId!.Value, out var need);
        var mine = MyAssignment(delivery, volunteer);
        var unlocked = mine is not null && cancellationReason is null;
        double? pickupLat = (double?)donation?.CollectionLatitude, pickupLng = (double?)donation?.CollectionLongitude;
        double? dropLat = need?.Latitude, dropLng = need?.Longitude;
        (string Name, string? Phone) recipient = default;
        var hasRecipient = need is not null && Guid.TryParse(need.OwnerId, out var ownerId)
            && context.Recipients.TryGetValue(ownerId, out recipient);

        var pickup = new VolunteerTaskPoint(
            AreaOf(donation?.CollectionAddress),
            unlocked ? pickupLat : Approx(pickupLat), unlocked ? pickupLng : Approx(pickupLng), !unlocked,
            unlocked ? donation?.CollectionAddress : null,
            unlocked ? donation?.DonorName : null,
            unlocked ? donation?.DonorPhone : null);
        // The recipient's exact location and contact are revealed only after the items are picked up from the donor.
        var dropoffUnlocked = unlocked && delivery.PickedUpAtUtc is not null;
        var dropoff = new VolunteerTaskPoint(
            AreaOf(need?.LocationDescription),
            dropoffUnlocked ? dropLat : Approx(dropLat), dropoffUnlocked ? dropLng : Approx(dropLng), !dropoffUnlocked,
            dropoffUnlocked ? need?.LocationDescription : null,
            dropoffUnlocked && hasRecipient ? recipient.Name : null,
            dropoffUnlocked && hasRecipient ? recipient.Phone : null);

        double? fromMe = myLat is not null && myLng is not null && pickupLat is not null && pickupLng is not null
            ? Math.Round(DistanceKm(myLat.Value, myLng.Value, pickupLat.Value, pickupLng.Value), 1) : null;
        double? route = pickupLat is not null && pickupLng is not null && dropLat is not null && dropLng is not null
            ? Math.Round(DistanceKm(pickupLat.Value, pickupLng.Value, dropLat.Value, dropLng.Value), 1) : null;
        var urgency = need?.Urgency ?? ReliefUrgency.Normal;
        return new VolunteerTaskResponse(
            delivery.Id, TaskCode(delivery.Id), cancellationReason is null ? StageOf(delivery) : "Cancelled", "Local delivery",
            urgency.ToString(), urgency is ReliefUrgency.High or ReliefUrgency.Critical, mine is not null && cancellationReason is null,
            delivery.CreatedAtUtc, mine?.RespondedAtUtc,
            mine?.RespondedAtUtc is DateTime accepted && delivery.Status == DeliveryStatus.Accepted ? accepted + CollectWindow : null,
            delivery.PickupArrivedAtUtc, delivery.PickedUpAtUtc, delivery.DestinationArrivedAtUtc, delivery.CompletedAtUtc,
            fromMe, route, pickup, dropoff, Items(delivery), cancellationReason);
    }

    private static IReadOnlyList<VolunteerTaskItem> Items(ReliefDelivery delivery) => delivery.Items
        .OrderBy(i => i.Name)
        .Select(i => new VolunteerTaskItem(i.Id, i.Name, i.Category.ToString(), i.UnitOfMeasurement,
            i.PlannedQuantity, i.PickedUpQuantity, i.ConfirmedReceivedQuantity)).ToList();

    public static string StageOf(ReliefDelivery delivery) => delivery.Status switch
    {
        DeliveryStatus.PendingAssignment => "Open",
        DeliveryStatus.Accepted => delivery.PickupArrivedAtUtc is null ? "Accepted" : "ArrivedAtPickup",
        DeliveryStatus.PickedUp => "Collected",
        DeliveryStatus.InTransit => delivery.DestinationArrivedAtUtc is null ? "OnTheWay" : "ArrivedAtDestination",
        DeliveryStatus.Delivered or DeliveryStatus.PartiallyDelivered => "Delivered",
        DeliveryStatus.Cancelled => "Cancelled",
        _ => delivery.Status.ToString()
    };

    public static string TaskCode(Guid id) => "DN-" + id.ToString("N")[..6].ToUpperInvariant();

    public static string AreaOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return "Unknown area";
        var parts = address.Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var area = parts.Length == 0 ? address.Trim() : parts[^1];
        return area.Length > 60 ? area[..60] : area;
    }

    private static double? Approx(double? coordinate) => coordinate is null ? null : Math.Round(coordinate.Value, 2);

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double r = 6371.0088;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private static VolunteerPresenceResponse ToPresence(VolunteerPresence x) =>
        new(x.IsOnline, x.Latitude, x.Longitude, x.OnlineSinceUtc, x.LastSeenAtUtc);

    private async Task NotifyDonorAsync(ReliefDelivery delivery, CancellationToken ct)
    {
        var donor = await db.Donations.AsNoTracking().Where(x => x.Id == delivery.DonationId).Select(x => x.DonorUserId).SingleAsync(ct);
        Stage(donor, delivery.Id);
    }

    private async Task NotifyRecipientAsync(ReliefDelivery delivery, CancellationToken ct)
    {
        var owner = await db.ReliefRequests.AsNoTracking().Where(x => x.Id == delivery.ReliefRequestId).Select(x => x.OwnerId).SingleOrDefaultAsync(ct);
        if (Guid.TryParse(owner, out var recipient)) Stage(recipient, delivery.Id);
    }

    private void Stage(Guid user, Guid deliveryId)
    {
        if (notifications is null || user == Guid.Empty) return;
        notifications.Stage(new NotificationWriteRequest(user, NotificationType.RequestUpdated, deliveryId, Guid.NewGuid()));
    }

    private byte[] ComputeHash(Guid deliveryId, string purpose, string value)
    {
        var keyText = otpOptions.Value.HashingKey;
        if (string.IsNullOrWhiteSpace(keyText)) throw new InvalidOperationException("Otp:HashingKey is missing.");
        var key = Convert.FromBase64String(keyText);
        try
        {
            var message = Encoding.UTF8.GetBytes($"Aran.VolunteerTask.{purpose}.v1:{deliveryId:D}:{value}");
            return HMACSHA256.HashData(key, message);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private DateTime Now()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc); // Postgres microsecond precision
    }

    private DateTime NextAfter(DateTime previous)
    {
        var now = Now();
        return now > previous ? now : previous.AddTicks(10);
    }

    private static bool IsConcurrencyFailure(Exception ex) =>
        ex is DbUpdateConcurrencyException
        || (ex is DbUpdateException or InvalidOperationException && ex.InnerException is Npgsql.PostgresException { SqlState: "40001" or "23505" })
        || ex is Npgsql.PostgresException { SqlState: "40001" or "23505" };
}

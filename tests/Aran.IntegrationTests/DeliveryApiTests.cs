using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public sealed class DeliveryApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private readonly RescueLinkWebApplicationFactory _factory;

    public DeliveryApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task AdminCreateDelivery_UsesTrustedAdminAndReturnsPrivacySafeDelivery()
    {
        var donorId = Guid.NewGuid();
        var donation = SeedDonation(donorId);
        var hub = SeedHub();
        var response = await Client(Token(Guid.NewGuid(), "admin")).PostAsJsonAsync(
            "/api/rescuelink/admin/deliveries", CreateRequest(donation, hub, donorId));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private donor contact", body);
        Assert.DoesNotContain("private donor address", body);
        Assert.DoesNotContain("private hub address", body);
        Assert.DoesNotContain(donorId.ToString(), body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal((int)DeliveryStatus.Assigned, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("completedAtUtc").ValueKind);
        Assert.Equal(2, json.RootElement.GetProperty("statusHistory").GetArrayLength());
    }

    [Fact]
    public async Task CreateDelivery_RequiresSharedAdmin_AndBlocksUnverifiedVolunteerAssignment()
    {
        var donorId = Guid.NewGuid();
        var donation = SeedDonation(donorId);
        var hub = SeedHub();
        var request = CreateRequest(donation, hub, Guid.NewGuid(), DeliveryActorType.Volunteer);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().PostAsJsonAsync("/api/rescuelink/admin/deliveries", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client(Token(Guid.NewGuid(), "donor")).PostAsJsonAsync("/api/rescuelink/admin/deliveries", request)).StatusCode);
        var blocked = await Client(Token(Guid.NewGuid(), "admin")).PostAsJsonAsync("/api/rescuelink/admin/deliveries", request);
        Assert.Equal(HttpStatusCode.NotImplemented, blocked.StatusCode);
        Assert.DoesNotContain(_factory.DeliveryRepository.Snapshot(), row => row.DonationId == donation.Id);

        var sourceHub = SeedHub(); var destinationHub = SeedHub();
        var staffRequest = new
        {
            routeType = (int)DeliveryRouteType.HubToHub,
            inventoryTransferId = Guid.NewGuid(),
            sourceReliefHubId = sourceHub.Id,
            destinationReliefHubId = destinationHub.Id,
            intendedAssigneeUserId = Guid.NewGuid(),
            intendedAssigneeType = (int)DeliveryActorType.AuthorizedHubStaff,
            items = new[] { new { inventoryItemId = Guid.NewGuid(), plannedQuantity = 1m } }
        };
        var blockedStaff = await Client(Token(Guid.NewGuid(), "admin")).PostAsJsonAsync(
            "/api/rescuelink/admin/deliveries", staffRequest);
        Assert.Equal(HttpStatusCode.NotImplemented, blockedStaff.StatusCode);
    }

    [Fact]
    public async Task AssignedActorCanListAndReadDelivery_ButOtherDonorCannot()
    {
        var donorId = Guid.NewGuid(); var donation = SeedDonation(donorId); var hub = SeedHub();
        var id = await CreateAsAdmin(donation, hub, donorId);
        var donor = Client(Token(donorId, "donor"));
        Assert.Equal(HttpStatusCode.OK, (await donor.GetAsync("/api/rescuelink/deliveries/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await donor.GetAsync($"/api/rescuelink/deliveries/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client(Token(Guid.NewGuid(), "donor")).GetAsync($"/api/rescuelink/deliveries/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().GetAsync("/api/rescuelink/deliveries/me")).StatusCode);
    }

    [Fact]
    public async Task VolunteerReadsFailClosedWithoutReturningDeliveryMetadata_IncludingDualRoleAccounts()
    {
        var donorId = Guid.NewGuid();
        var donation = SeedDonation(donorId);
        var deliveryId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await _factory.DeliveryRepository.CreateAsync(new ReliefDelivery
        {
            Id = deliveryId,
            RouteType = DeliveryRouteType.DonorToHub,
            DonationId = donation.Id,
            DestinationReliefHubId = Guid.NewGuid(),
            Status = DeliveryStatus.Assigned,
            CreatedByActorUserId = Guid.NewGuid(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            Assignments =
            [
                new DeliveryAssignment
                {
                    Id = Guid.NewGuid(), DeliveryId = deliveryId, AssignedActorUserId = donorId,
                    ActorType = DeliveryActorType.Volunteer, AssignedByUserId = Guid.NewGuid(),
                    Status = DeliveryAssignmentStatus.Accepted, AssignedAtUtc = now, RespondedAtUtc = now
                }
            ],
            StatusHistory =
            [
                new DeliveryStatusHistory
                {
                    Id = Guid.NewGuid(), DeliveryId = deliveryId, NewStatus = DeliveryStatus.Assigned,
                    ActorUserId = Guid.NewGuid(), TimestampUtc = now
                }
            ]
        });

        var volunteer = Client(Token(donorId, "volunteer"));
        var list = await volunteer.GetAsync("/api/rescuelink/deliveries/me");
        Assert.Equal(HttpStatusCode.NotImplemented, list.StatusCode);
        Assert.DoesNotContain(deliveryId.ToString(), await list.Content.ReadAsStringAsync());
        var detail = await volunteer.GetAsync($"/api/rescuelink/deliveries/{deliveryId}");
        Assert.Equal(HttpStatusCode.NotImplemented, detail.StatusCode);
        var detailBody = await detail.Content.ReadAsStringAsync();
        Assert.DoesNotContain(deliveryId.ToString(), detailBody);
        Assert.DoesNotContain("private donor contact", detailBody);
        Assert.DoesNotContain("private donor address", detailBody);
        Assert.DoesNotContain("statusHistory", detailBody, StringComparison.OrdinalIgnoreCase);

        var dualRole = Client(Token(donorId, "donor", "volunteer"));
        var dualList = await dualRole.GetAsync("/api/rescuelink/deliveries/me");
        Assert.Equal(HttpStatusCode.OK, dualList.StatusCode);
        using var json = JsonDocument.Parse(await dualList.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Empty(json.RootElement.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotImplemented,
            (await dualRole.GetAsync($"/api/rescuelink/deliveries/{deliveryId}")).StatusCode);
    }

    [Fact]
    public async Task DonorCanAcceptAssignment_AndRejectingAssignmentReturnsDeliveryToPending()
    {
        var donorId = Guid.NewGuid(); var donation = SeedDonation(donorId); var hub = SeedHub();
        var acceptId = await CreateAsAdmin(donation, hub, donorId);
        var donor = Client(Token(donorId, "donor"));
        var accepted = await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{acceptId}/acceptance", new { accept = true });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using (var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync()))
            Assert.Equal((int)DeliveryStatus.Accepted, json.RootElement.GetProperty("status").GetInt32());

        var rejectId = await CreateAsAdmin(donation, hub, donorId);
        var rejected = await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{rejectId}/acceptance",
            new { accept = false, rejectionReason = "  Cannot collect today  " });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        using var rejectedJson = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal((int)DeliveryStatus.PendingAssignment, rejectedJson.RootElement.GetProperty("status").GetInt32());
        Assert.Equal((int)DeliveryAssignmentStatus.Rejected,
            rejectedJson.RootElement.GetProperty("assignments")[0].GetProperty("status").GetInt32());
        Assert.DoesNotContain("Cannot collect", await rejected.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DonorCanRecordPickupAndAllowedStatuses_ButCannotRepeatOrSkipTransitions()
    {
        var donorId = Guid.NewGuid(); var donation = SeedDonation(donorId); var hub = SeedHub();
        var id = await CreateAsAdmin(donation, hub, donorId);
        var donor = Client(Token(donorId, "donor"));
        Assert.Equal(HttpStatusCode.OK,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/acceptance", new { accept = true })).StatusCode);
        using var created = JsonDocument.Parse(await (await donor.GetAsync($"/api/rescuelink/deliveries/{id}")).Content.ReadAsStringAsync());
        var itemId = created.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
        var pickup = new { items = new[] { new { deliveryItemId = itemId, pickedUpQuantity = 2m } } };
        Assert.Equal(HttpStatusCode.OK, (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/pickup", pickup)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/pickup", pickup)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.InTransit })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.InTransit })).StatusCode);
        var awaiting = await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.AwaitingConfirmation });
        Assert.Equal(HttpStatusCode.OK, awaiting.StatusCode);
        using var result = JsonDocument.Parse(await awaiting.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("completedAtUtc").ValueKind);
        Assert.Equal((int)DeliveryStatus.AwaitingConfirmation, result.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.Delivered })).StatusCode);
    }

    [Fact]
    public async Task ConfirmationIsBlockedWithoutReceiverAndSettlement_AndDoesNotCompleteOrMoveStock()
    {
        var donorId = Guid.NewGuid(); var donation = SeedDonation(donorId); var hub = SeedHub();
        var id = await CreateAsAdmin(donation, hub, donorId);
        var donor = Client(Token(donorId, "donor"));
        await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/acceptance", new { accept = true });
        using var initial = JsonDocument.Parse(await (await donor.GetAsync($"/api/rescuelink/deliveries/{id}")).Content.ReadAsStringAsync());
        var itemId = initial.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
        await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/pickup", new { items = new[] { new { deliveryItemId = itemId, pickedUpQuantity = 2m } } });
        await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.InTransit });
        await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/status", new { status = (int)DeliveryStatus.AwaitingConfirmation });
        var before = (await _factory.InventoryRepository.GetInventoryItemsByHubIdAsync(hub.Id)).Sum(x => x.AvailableQuantity);
        var receipt = await donor.PostAsJsonAsync($"/api/rescuelink/deliveries/{id}/confirmation", new
        {
            confirmationOperationReference = "delivery-ref-1",
            items = new[] { new { deliveryItemId = itemId, confirmedReceivedQuantity = 2m } }
        });
        Assert.Equal(HttpStatusCode.NotImplemented, receipt.StatusCode);
        var afterDelivery = await donor.GetAsync($"/api/rescuelink/deliveries/{id}");
        using var after = JsonDocument.Parse(await afterDelivery.Content.ReadAsStringAsync());
        Assert.Equal((int)DeliveryStatus.AwaitingConfirmation, after.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.Null, after.RootElement.GetProperty("completedAtUtc").ValueKind);
        Assert.Empty(after.RootElement.GetProperty("confirmations").EnumerateArray());
        Assert.Equal(before, (await _factory.InventoryRepository.GetInventoryItemsByHubIdAsync(hub.Id)).Sum(x => x.AvailableQuantity));
    }

    [Fact]
    public async Task InvalidAndDuplicateDeliveryOperationsReturnNonSuccessResponses()
    {
        var donorId = Guid.NewGuid(); var donation = SeedDonation(donorId); var hub = SeedHub();
        var id = await CreateAsAdmin(donation, hub, donorId);
        var donor = Client(Token(donorId, "donor"));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/acceptance", new { accept = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/pickup", new { items = new[] { new { deliveryItemId = Guid.NewGuid(), pickedUpQuantity = 1m } } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/acceptance", new { accept = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/deliveries/{id}/acceptance", new { accept = true })).StatusCode);
    }

    private async Task<Guid> CreateAsAdmin(Donation donation, ReliefHub hub, Guid assignee)
    {
        var response = await Client(Token(Guid.NewGuid(), "admin")).PostAsJsonAsync(
            "/api/rescuelink/admin/deliveries", CreateRequest(donation, hub, assignee));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private Donation SeedDonation(Guid donorId)
    {
        var now = DateTime.UtcNow;
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = donorId, DonorName = "Synthetic donor",
            DonorPhone = "private donor contact", CollectionAddress = "private donor address",
            DeliveryMethod = DonationDeliveryMethod.SelfDelivery, Status = DonationStatus.Accepted,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        donation.Items.Add(new DonationItem
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, Category = DonationCategory.Food,
            Name = "Rice", Quantity = 2m, UnitOfMeasurement = "kg"
        });
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, NewStatus = DonationStatus.Accepted,
            ActorUserId = Guid.NewGuid(), TimestampUtc = now
        });
        _factory.DonationRepository.Seed(donation);
        return donation;
    }

    private ReliefHub SeedHub()
    {
        var hub = new ReliefHub
        {
            Id = Guid.NewGuid(), Name = "Synthetic hub", Address = "private hub address",
            District = "Colombo", IsActive = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.ReliefHubs.Add(hub);
        db.SaveChanges();
        return hub;
    }

    private static object CreateRequest(Donation donation, ReliefHub hub, Guid assignee,
        DeliveryActorType actorType = DeliveryActorType.Donor) => new
    {
        routeType = (int)DeliveryRouteType.DonorToHub,
        donationId = donation.Id,
        destinationReliefHubId = hub.Id,
        intendedAssigneeUserId = assignee,
        intendedAssigneeType = (int)actorType,
        items = new[] { new { donationItemId = donation.Items.Single().Id, plannedQuantity = 2m } }
    };

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private string Token(Guid subject, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>().CreateAccessToken(subject, roles);
    }
}

/// <summary>In-memory HTTP-test repository only; persistence behavior is covered by repository tests.</summary>
internal sealed class TestDeliveryRepository : IDeliveryRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ReliefDelivery> _rows = [];

    public IReadOnlyList<ReliefDelivery> Snapshot()
    {
        lock (_gate) return _rows.Values.Select(Copy).ToArray();
    }

    public Task<ReliefDelivery?> GetByIdAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_rows.TryGetValue(deliveryId, out var value) ? Copy(value) : null);
    }

    public Task<IReadOnlyList<ReliefDelivery>> GetByAssignedActorAsync(Guid actorUserId, CancellationToken cancellationToken = default) =>
        List(x => x.Assignments.Any(a => a.AssignedActorUserId == actorUserId), cancellationToken);
    public Task<IReadOnlyList<ReliefDelivery>> GetByDonationIdAsync(Guid donationId, CancellationToken cancellationToken = default) =>
        List(x => x.DonationId == donationId, cancellationToken);
    public Task<IReadOnlyList<ReliefDelivery>> GetByInventoryTransferIdAsync(Guid inventoryTransferId, CancellationToken cancellationToken = default) =>
        List(x => x.InventoryTransferId == inventoryTransferId, cancellationToken);
    public Task<IReadOnlyList<ReliefDelivery>> GetByReliefRequestIdAsync(Guid reliefRequestId, CancellationToken cancellationToken = default) =>
        List(x => x.ReliefRequestId == reliefRequestId, cancellationToken);

    public Task<IReadOnlyList<DeliveryStatusHistory>> GetStatusHistoryAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<DeliveryStatusHistory>>(
            _rows.TryGetValue(deliveryId, out var d) ? d.StatusHistory.Select(Copy).ToArray() : []);
    }

    public Task CreateAsync(ReliefDelivery delivery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            if (!_rows.TryAdd(delivery.Id, Copy(delivery))) throw new InvalidOperationException("Duplicate test delivery.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DeliveryAssignment>> GetAssignmentsAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<DeliveryAssignment>>(
            _rows.TryGetValue(deliveryId, out var d) ? d.Assignments.Select(Copy).ToArray() : []);
    }

    public Task<DeliveryAssignment?> GetActiveAssignmentAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_rows.TryGetValue(deliveryId, out var d)) return Task.FromResult<DeliveryAssignment?>(null);
            var matches = d.Assignments.Where(a => a.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted).ToArray();
            if (matches.Length > 1) throw new InvalidOperationException("Multiple active test assignments.");
            return Task.FromResult(matches.SingleOrDefault() is { } a ? Copy(a) : null);
        }
    }

    public Task SaveAssignmentAtomicallyAsync(DeliveryAssignment assignment, DeliveryStatusHistory statusHistory,
        DeliveryStatus expectedDeliveryStatus, DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var d = Required(assignment.DeliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
            if (d.Assignments.Any(a => a.Status is DeliveryAssignmentStatus.Pending or DeliveryAssignmentStatus.Accepted))
                throw new DbUpdateConcurrencyException("Active assignment exists.");
            d.Assignments.Add(Copy(assignment));
            d.Status = statusHistory.NewStatus; d.UpdatedAtUtc = statusHistory.TimestampUtc;
            d.StatusHistory.Add(Copy(statusHistory));
        }
        return Task.CompletedTask;
    }

    public Task SaveAssignmentResponseAtomicallyAsync(DeliveryAssignment assignment,
        DeliveryAssignmentStatus expectedAssignmentStatus, DateTime expectedAssignmentAssignedAtUtc,
        DeliveryStatusHistory? statusHistory, DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var d = Required(assignment.DeliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
            var existing = d.Assignments.SingleOrDefault(a => a.Id == assignment.Id)
                ?? throw new KeyNotFoundException("Assignment not found.");
            if (existing.Status != expectedAssignmentStatus || existing.AssignedAtUtc != expectedAssignmentAssignedAtUtc)
                throw new DbUpdateConcurrencyException("Assignment changed.");
            existing.Status = assignment.Status; existing.RespondedAtUtc = assignment.RespondedAtUtc;
            existing.RejectionReason = assignment.RejectionReason;
            if (statusHistory is not null)
            {
                d.Status = statusHistory.NewStatus; d.UpdatedAtUtc = statusHistory.TimestampUtc;
                d.StatusHistory.Add(Copy(statusHistory));
            }
        }
        return Task.CompletedTask;
    }

    public Task SavePickupAtomicallyAsync(Guid deliveryId, IReadOnlyList<DeliveryItem> updatedItems,
        DateTime pickedUpAtUtc, DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus,
        DateTime expectedDeliveryUpdatedAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var d = Required(deliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
            foreach (var item in updatedItems)
            {
                var current = d.Items.Single(x => x.Id == item.Id);
                current.PickedUpQuantity = item.PickedUpQuantity;
            }
            d.PickedUpAtUtc = pickedUpAtUtc; d.Status = statusHistory.NewStatus;
            d.UpdatedAtUtc = statusHistory.TimestampUtc; d.StatusHistory.Add(Copy(statusHistory));
        }
        return Task.CompletedTask;
    }

    public Task SaveStatusTransitionAtomicallyAsync(Guid deliveryId, DeliveryStatus newStatus, string? normalizedReason,
        DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus, DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var d = Required(deliveryId, expectedDeliveryStatus, expectedDeliveryUpdatedAtUtc);
            d.Status = newStatus; d.UpdatedAtUtc = statusHistory.TimestampUtc;
            d.StatusHistory.Add(Copy(statusHistory));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DeliveryConfirmation>> GetConfirmationsAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<DeliveryConfirmation>>(
            _rows.TryGetValue(deliveryId, out var d) ? d.Confirmations.ToArray() : []);
    }

    public Task<bool> ConfirmationOperationReferenceExistsAsync(Guid deliveryId, ReadOnlyMemory<byte> canonicalOperationReferenceKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_rows.TryGetValue(deliveryId, out var d)
            && d.Confirmations.Any(c => c.ConfirmationOperationReferenceKey.SequenceEqual(canonicalOperationReferenceKey.ToArray())));
    }

    public Task ConfirmReceiptAtomicallyAsync(Guid deliveryId, IReadOnlyList<DeliveryConfirmation> confirmations,
        IReadOnlyList<DeliveryItem> updatedItems, DeliveryStatus resultingStatus, DateTime? completedAtUtc,
        DeliveryStatusHistory statusHistory, DeliveryStatus expectedDeliveryStatus, DateTime expectedDeliveryUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Test API host does not enable receipt settlement.");

    private Task<IReadOnlyList<ReliefDelivery>> List(Func<ReliefDelivery, bool> filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<ReliefDelivery>>(_rows.Values.Where(filter).Select(Copy).ToArray());
    }

    private ReliefDelivery Required(Guid id, DeliveryStatus expectedStatus, DateTime expectedUpdatedAt)
    {
        if (!_rows.TryGetValue(id, out var d)) throw new KeyNotFoundException("Delivery not found.");
        if (d.Status != expectedStatus || d.UpdatedAtUtc != expectedUpdatedAt)
            throw new DbUpdateConcurrencyException("Delivery changed.");
        return d;
    }

    private static ReliefDelivery Copy(ReliefDelivery d) => new()
    {
        Id = d.Id, RouteType = d.RouteType, DonationId = d.DonationId, InventoryTransferId = d.InventoryTransferId,
        ReliefRequestId = d.ReliefRequestId, SourceReliefHubId = d.SourceReliefHubId,
        DestinationReliefHubId = d.DestinationReliefHubId, DestinationShelterId = d.DestinationShelterId,
        Status = d.Status, CreatedByActorUserId = d.CreatedByActorUserId, CreatedAtUtc = d.CreatedAtUtc,
        UpdatedAtUtc = d.UpdatedAtUtc, PickedUpAtUtc = d.PickedUpAtUtc, CompletedAtUtc = d.CompletedAtUtc,
        Items = d.Items.Select(i => new DeliveryItem
        {
            Id = i.Id, DeliveryId = i.DeliveryId, DonationItemId = i.DonationItemId, InventoryItemId = i.InventoryItemId,
            InventoryAllocationId = i.InventoryAllocationId, Name = i.Name, Category = i.Category,
            UnitOfMeasurement = i.UnitOfMeasurement, PlannedQuantity = i.PlannedQuantity,
            PickedUpQuantity = i.PickedUpQuantity, ConfirmedReceivedQuantity = i.ConfirmedReceivedQuantity
        }).ToList(),
        Assignments = d.Assignments.Select(Copy).ToList(),
        StatusHistory = d.StatusHistory.Select(Copy).ToList(),
        Confirmations = d.Confirmations.Select(c => new DeliveryConfirmation
        {
            Id = c.Id, DeliveryId = c.DeliveryId, DeliveryItemId = c.DeliveryItemId,
            ConfirmedReceivedQuantity = c.ConfirmedReceivedQuantity, MissingQuantity = c.MissingQuantity,
            ConfirmingActorUserId = c.ConfirmingActorUserId,
            ConfirmationOperationReference = c.ConfirmationOperationReference,
            ConfirmationOperationReferenceKey = c.ConfirmationOperationReferenceKey.ToArray(),
            DiscrepancyNotes = c.DiscrepancyNotes, ConfirmedAtUtc = c.ConfirmedAtUtc
        }).ToList()
    };

    private static DeliveryAssignment Copy(DeliveryAssignment a) => new()
    {
        Id = a.Id, DeliveryId = a.DeliveryId, AssignedActorUserId = a.AssignedActorUserId,
        ActorType = a.ActorType, AssignedByUserId = a.AssignedByUserId, Status = a.Status,
        AssignedAtUtc = a.AssignedAtUtc, RespondedAtUtc = a.RespondedAtUtc, RejectionReason = a.RejectionReason
    };

    private static DeliveryStatusHistory Copy(DeliveryStatusHistory h) => new()
    {
        Id = h.Id, DeliveryId = h.DeliveryId, PreviousStatus = h.PreviousStatus, NewStatus = h.NewStatus,
        ActorUserId = h.ActorUserId, Reason = h.Reason, TimestampUtc = h.TimestampUtc
    };
}

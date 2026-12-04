using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Xunit;

namespace Aran.UnitTests;

public sealed class DeliveryServiceTests
{
    private const string ReliefNamespace = "Aran.Api.Modules.RescueLink.Relief.";
    private static readonly DateTime FixedUtc = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Assembly ApiAssembly = typeof(DeliveryService).Assembly;

    [Fact]
    [Trait("TestCase", "DEL-01")]
    public void DEL01_BuildDelivery_CreatesValidDonorToHubDelivery()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToHub);

        // Act
        var delivery = BuildDelivery(fixture, FixedUtc);

        // Assert
        AssertBuiltDelivery(fixture, delivery, DeliveryRouteType.DonorToHub);
        Assert.Equal(fixture.Donation.Id, delivery.DonationId);
        Assert.Equal(fixture.DestinationHubId, delivery.DestinationReliefHubId);
    }

    [Fact]
    [Trait("TestCase", "DEL-02")]
    public void DEL02_BuildDelivery_CreatesValidDonorToShelterDelivery()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToShelter);

        // Act
        var delivery = BuildDelivery(fixture, FixedUtc);

        // Assert
        AssertBuiltDelivery(fixture, delivery, DeliveryRouteType.DonorToShelter);
        Assert.Equal(fixture.Donation.Id, delivery.DonationId);
        Assert.Equal(fixture.ShelterId, delivery.DestinationShelterId);
    }

    [Fact]
    [Trait("TestCase", "DEL-03")]
    public void DEL03_BuildDelivery_CreatesValidHubToHubDelivery()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToHub);

        // Act
        var delivery = BuildDelivery(fixture, FixedUtc);

        // Assert
        AssertBuiltDelivery(fixture, delivery, DeliveryRouteType.HubToHub);
        Assert.Equal(fixture.Transfer!.Id, delivery.InventoryTransferId);
        Assert.Equal(fixture.SourceHubId, delivery.SourceReliefHubId);
        Assert.Equal(fixture.DestinationHubId, delivery.DestinationReliefHubId);
    }

    [Fact]
    [Trait("TestCase", "DEL-04")]
    public void DEL04_BuildDelivery_CreatesValidHubToShelterDelivery()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToShelter);

        // Act
        var delivery = BuildDelivery(fixture, FixedUtc);

        // Assert
        AssertBuiltDelivery(fixture, delivery, DeliveryRouteType.HubToShelter);
        Assert.Equal(fixture.ReliefRequestId, delivery.ReliefRequestId);
        Assert.Equal(fixture.SourceHubId, delivery.SourceReliefHubId);
        Assert.Equal(fixture.ShelterId, delivery.DestinationShelterId);
    }

    [Fact]
    [Trait("TestCase", "DEL-05")]
    public void DEL05_BuildDelivery_RejectsMissingRequiredRouteReferences()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToHub);
        fixture.Request.DestinationReliefHubId = null;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-06")]
    public void DEL06_BuildDelivery_RejectsConflictingRouteReferences()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToHub);
        fixture.Request.InventoryTransferId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-07")]
    public void DEL07_BuildDelivery_RejectsIdenticalSourceAndDestinationHubs()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToHub);
        fixture.Request.DestinationReliefHubId = fixture.Request.SourceReliefHubId;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-08")]
    public void DEL08_BuildDelivery_RejectsIneligibleDonationStatus()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToHub);
        fixture.Donation.Status = DonationStatus.Pending;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-09")]
    public void DEL09_BuildDelivery_RejectsDonationItemOwnedByDifferentDonation()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.DonorToHub);
        fixture.DonationItemSource = CreateInternalRecord("TrustedDeliveryItemSource",
            "Rice", DonationCategory.Food, "kg", 10m, Guid.NewGuid());

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-10")]
    public void DEL10_BuildDelivery_RejectsIneligibleInventoryTransfer()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToHub);
        fixture.Transfer!.Status = InventoryTransferStatus.InTransit;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-11")]
    public void DEL11_BuildDelivery_RejectsInvalidTransferReferencesAndQuantities()
    {
        // Arrange
        var wrongTransferId = BuildFixture(DeliveryRouteType.HubToHub);
        wrongTransferId.Transfer!.Id = Guid.NewGuid();
        var negativePreviouslyDelivered = BuildFixture(DeliveryRouteType.HubToHub);
        negativePreviouslyDelivered.TransferQuantityAlreadyDelivered = -1m;
        var exceedsRemainingTransfer = BuildFixture(DeliveryRouteType.HubToHub);
        exceedsRemainingTransfer.TransferQuantityAlreadyDelivered = exceedsRemainingTransfer.Transfer!.TransferQuantity;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(wrongTransferId, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildDelivery(negativePreviouslyDelivered, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildDelivery(exceedsRemainingTransfer, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-12")]
    public void DEL12_BuildDelivery_RejectsInvalidInventoryAllocation()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToShelter);
        fixture.AllocationStatus = InventoryAllocationStatus.Pending;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-13")]
    public void DEL13_BuildDelivery_RejectsPlannedQuantityAboveAllocationRemaining()
    {
        // Arrange
        var fixture = BuildFixture(DeliveryRouteType.HubToShelter);
        fixture.AllocationRemaining = 2m;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-14")]
    public void DEL14_BuildDelivery_RejectsIneligibleOrMismatchedHubsAndShelters()
    {
        // Arrange
        var inactiveSource = BuildFixture(DeliveryRouteType.HubToHub);
        inactiveSource.SourceHubEligible = false;
        var mismatchedDestination = BuildFixture(DeliveryRouteType.DonorToHub);
        mismatchedDestination.DestinationHubVerificationId = Guid.NewGuid();
        var ineligibleShelter = BuildFixture(DeliveryRouteType.DonorToShelter);
        ineligibleShelter.ShelterEligible = false;
        var mismatchedShelter = BuildFixture(DeliveryRouteType.DonorToShelter);
        mismatchedShelter.ShelterVerificationId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildDelivery(inactiveSource, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildDelivery(mismatchedDestination, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildDelivery(ineligibleShelter, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildDelivery(mismatchedShelter, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-15")]
    public void DEL15_Assign_CreatesVerifiedRouteEligibleAssignment()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub);
        var actorId = Guid.NewGuid();
        var assignedBy = Guid.NewGuid();
        var verification = TrustedAssignee(actorId, delivery, DeliveryActorType.Volunteer, true);

        // Act
        Invoke("Assign", [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            delivery, actorId, DeliveryActorType.Volunteer, assignedBy, verification, FixedUtc);

        // Assert
        Assert.Equal(DeliveryStatus.Assigned, delivery.Status);
        var assignment = Assert.Single(delivery.Assignments);
        Assert.NotEqual(Guid.Empty, assignment.Id);
        Assert.Equal(delivery.Id, assignment.DeliveryId);
        Assert.Equal(actorId, assignment.AssignedActorUserId);
        Assert.Equal(assignedBy, assignment.AssignedByUserId);
        Assert.Equal(DeliveryAssignmentStatus.Pending, assignment.Status);
        Assert.Equal(FixedUtc, assignment.AssignedAtUtc);
        var history = Assert.Single(delivery.StatusHistory);
        Assert.Equal(DeliveryStatus.PendingAssignment, history.PreviousStatus);
        Assert.Equal(DeliveryStatus.Assigned, history.NewStatus);
    }

    [Fact]
    [Trait("TestCase", "DEL-16")]
    public void DEL16_Assign_RejectsActorTypeNotAllowedByRoute()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.HubToHub);
        var actorId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Invoke("Assign",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            delivery, actorId, DeliveryActorType.Volunteer, Guid.NewGuid(), TrustedAssignee(actorId, delivery, DeliveryActorType.Volunteer, true), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-17")]
    public void DEL17_Assign_RejectsDonorWithoutMatchingOwnershipProof()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub);
        delivery.DonationId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var verification = TrustedAssignee(actorId, delivery, DeliveryActorType.Donor, true,
            donationId: delivery.DonationId, donationOwnerId: Guid.NewGuid());

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Invoke("Assign",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            delivery, actorId, DeliveryActorType.Donor, Guid.NewGuid(), verification, FixedUtc));
        Assert.Empty(delivery.Assignments);
        Assert.Equal(DeliveryStatus.PendingAssignment, delivery.Status);
    }

    [Fact]
    [Trait("TestCase", "DEL-18")]
    public void DEL18_Assign_RejectsDuplicateActiveAssignment()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub);
        delivery.Assignments.Add(new DeliveryAssignment { Id = Guid.NewGuid(), DeliveryId = delivery.Id, Status = DeliveryAssignmentStatus.Pending });
        var actorId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Invoke("Assign",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            delivery, actorId, DeliveryActorType.Volunteer, Guid.NewGuid(), TrustedAssignee(actorId, delivery, DeliveryActorType.Volunteer, true), FixedUtc));
        Assert.Single(delivery.Assignments);
        Assert.Equal(DeliveryStatus.PendingAssignment, delivery.Status);
    }

    [Fact]
    [Trait("TestCase", "DEL-19")]
    public void DEL19_RespondAssignment_AcceptsMatchingPendingAssignment()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Assigned);
        var actorId = Guid.NewGuid();
        var assignment = PendingAssignment(delivery, actorId);
        var verification = AssignmentActor(actorId, delivery, assignment, true);

        // Act
        Invoke("RespondAssignment", [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryAcceptanceRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, assignment.Id, new DeliveryAcceptanceRequest { Accept = true }, verification, FixedUtc);

        // Assert
        Assert.Equal(DeliveryAssignmentStatus.Accepted, assignment.Status);
        Assert.Equal(FixedUtc, assignment.RespondedAtUtc);
        Assert.Null(assignment.RejectionReason);
        Assert.Equal(DeliveryStatus.Accepted, delivery.Status);
        Assert.Equal(DeliveryStatus.Accepted, Assert.Single(delivery.StatusHistory).NewStatus);
    }

    [Fact]
    [Trait("TestCase", "DEL-20")]
    public void DEL20_RespondAssignment_RejectsAndPreservesNormalizedReason()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Assigned);
        var actorId = Guid.NewGuid();
        var assignment = PendingAssignment(delivery, actorId);

        // Act
        Invoke("RespondAssignment", [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryAcceptanceRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, assignment.Id, new DeliveryAcceptanceRequest { Accept = false, RejectionReason = "  Cannot take route  " }, AssignmentActor(actorId, delivery, assignment, true), FixedUtc);

        // Assert
        Assert.Equal(DeliveryAssignmentStatus.Rejected, assignment.Status);
        Assert.Equal("Cannot take route", assignment.RejectionReason);
        Assert.Equal(FixedUtc, assignment.RespondedAtUtc);
        Assert.Equal(DeliveryStatus.PendingAssignment, delivery.Status);
        Assert.Equal("Cannot take route", Assert.Single(delivery.StatusHistory).Reason);
    }

    [Fact]
    [Trait("TestCase", "DEL-21")]
    public void DEL21_RespondAssignment_RejectsUnauthorizedAssignedActor()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Assigned);
        var ownerActorId = Guid.NewGuid();
        var assignment = PendingAssignment(delivery, ownerActorId);
        var otherActor = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Invoke("RespondAssignment",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryAcceptanceRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, assignment.Id, new DeliveryAcceptanceRequest { Accept = true }, AssignmentActor(otherActor, delivery, assignment, true), FixedUtc));
        Assert.Equal(DeliveryAssignmentStatus.Pending, assignment.Status);
        Assert.Equal(DeliveryStatus.Assigned, delivery.Status);
    }

    [Fact]
    [Trait("TestCase", "DEL-22")]
    public void DEL22_ConfirmPickup_RecordsValidAcceptedAssignmentPickup()
    {
        // Arrange
        var delivery = AcceptedDeliveryWithAssignment();
        var item = Assert.Single(delivery.Items);
        var request = PickupRequest(item.Id, 2m);

        // Act
        Invoke("ConfirmPickup", [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, request, AssignmentActor(delivery.Assignments.Single().AssignedActorUserId, delivery, delivery.Assignments.Single(), true), FixedUtc);

        // Assert
        Assert.Equal(2m, item.PickedUpQuantity);
        Assert.Equal(FixedUtc, delivery.PickedUpAtUtc);
        Assert.Equal(DeliveryStatus.PickedUp, delivery.Status);
        var history = Assert.Single(delivery.StatusHistory);
        Assert.Equal(DeliveryStatus.Accepted, history.PreviousStatus);
        Assert.Equal(DeliveryStatus.PickedUp, history.NewStatus);
    }

    [Fact]
    [Trait("TestCase", "DEL-23")]
    public void DEL23_ConfirmPickup_RejectsMissingAcceptedAssignment()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Accepted);
        var item = NewDeliveryItem(delivery, 2m);
        delivery.Items.Add(item);
        var actorId = Guid.NewGuid();
        var verification = CreateInternalRecord("TrustedAssignmentActor", actorId, delivery.Id, Guid.NewGuid(), true);

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, PickupRequest(item.Id, 1m), verification, FixedUtc));
        Assert.Equal(0m, item.PickedUpQuantity);
        Assert.Null(delivery.PickedUpAtUtc);
    }

    [Fact]
    [Trait("TestCase", "DEL-24")]
    public void DEL24_ConfirmPickup_RejectsQuantityAbovePlanned()
    {
        // Arrange
        var delivery = AcceptedDeliveryWithAssignment();
        var item = Assert.Single(delivery.Items);
        var before = item.PickedUpQuantity;

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            delivery, PickupRequest(item.Id, item.PlannedQuantity + 0.1m),
            AssignmentActor(delivery.Assignments.Single().AssignedActorUserId, delivery, delivery.Assignments.Single(), true), FixedUtc));
        Assert.Equal(before, item.PickedUpQuantity);
        Assert.Null(delivery.PickedUpAtUtc);
    }

    [Fact]
    [Trait("TestCase", "DEL-25")]
    public void DEL25_ConfirmPickup_RejectsDuplicateUnknownAndRepeatedPickup()
    {
        // Arrange
        var duplicateDelivery = AcceptedDeliveryWithAssignment();
        var duplicateItem = Assert.Single(duplicateDelivery.Items);
        var duplicateRequest = new DeliveryPickupRequest { Items = [new() { DeliveryItemId = duplicateItem.Id, PickedUpQuantity = 1m }, new() { DeliveryItemId = duplicateItem.Id, PickedUpQuantity = 1m }] };
        var unknownDelivery = AcceptedDeliveryWithAssignment();
        var unknownRequest = PickupRequest(Guid.NewGuid(), 1m);
        var repeatedDelivery = AcceptedDeliveryWithAssignment();
        repeatedDelivery.PickedUpAtUtc = FixedUtc.AddMinutes(-1);
        var repeatedItem = Assert.Single(repeatedDelivery.Items);

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            duplicateDelivery, duplicateRequest, ActorForAcceptedDelivery(duplicateDelivery), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            unknownDelivery, unknownRequest, ActorForAcceptedDelivery(unknownDelivery), FixedUtc));
        Assert.Throws<InvalidOperationException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            repeatedDelivery, PickupRequest(repeatedItem.Id, 1m), ActorForAcceptedDelivery(repeatedDelivery), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "DEL-26")]
    public void DEL26_AdvanceStatus_AppliesValidPickedUpToInTransitTransition()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.PickedUp);
        var actorId = Guid.NewGuid();

        // Act
        Invoke("AdvanceStatus", [typeof(ReliefDelivery), typeof(UpdateDeliveryStatusRequest), InternalType("TrustedDeliveryActor"), typeof(DateTime?)],
            delivery, new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit, Reason = "  On route  " }, DeliveryActor(actorId, delivery, true), FixedUtc);

        // Assert
        Assert.Equal(DeliveryStatus.InTransit, delivery.Status);
        Assert.Equal(FixedUtc, delivery.UpdatedAtUtc);
        var history = Assert.Single(delivery.StatusHistory);
        Assert.Equal(DeliveryStatus.PickedUp, history.PreviousStatus);
        Assert.Equal(DeliveryStatus.InTransit, history.NewStatus);
        Assert.Equal("On route", history.Reason);
    }

    [Fact]
    [Trait("TestCase", "DEL-27")]
    public void DEL27_AdvanceStatus_RejectsInvalidTransition()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.PendingAssignment);
        var actor = DeliveryActor(Guid.NewGuid(), delivery, true);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Invoke("AdvanceStatus",
            [typeof(ReliefDelivery), typeof(UpdateDeliveryStatusRequest), InternalType("TrustedDeliveryActor"), typeof(DateTime?)],
            delivery, new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, actor, FixedUtc));
        Assert.Equal(DeliveryStatus.PendingAssignment, delivery.Status);
        Assert.Empty(delivery.StatusHistory);
    }

    [Fact]
    [Trait("TestCase", "DEL-28")]
    public void DEL28_PlanConfirmation_PlansFullDeliveryAndCompletionTime()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(3m, 3m);
        var request = ConfirmationRequest((Assert.Single(delivery.Items).Id, 3m));

        // Act
        var plan = PlanConfirmation(delivery, request, Receiver(delivery), []);

        // Assert
        Assert.Equal(DeliveryStatus.Delivered, GetProperty<DeliveryStatus>(plan, "ResultingStatus"));
        Assert.Equal(FixedUtc, GetNullableDateTimeProperty(plan, "CompletedAtUtc"));
        var confirmation = Assert.Single(GetProperty<IReadOnlyList<DeliveryConfirmation>>(plan, "Confirmations"));
        Assert.Equal(3m, confirmation.ConfirmedReceivedQuantity);
        Assert.Equal(0m, confirmation.MissingQuantity);
        Assert.Equal("CONF-01", confirmation.ConfirmationOperationReference);
        Assert.Equal(DeliveryStatus.Delivered, GetProperty<DeliveryStatusHistory>(plan, "StatusHistory").NewStatus);
    }

    [Fact]
    [Trait("TestCase", "DEL-29")]
    public void DEL29_PlanConfirmation_PlansPartialDeliveryAndCountsPickupShortfallAsMissing()
    {
        // Arrange: one planned unit was not picked up; only the picked-up shortage is missing in transit.
        var delivery = AwaitingConfirmationDelivery(planned: 5m, pickedUp: 4m);
        var request = ConfirmationRequest((Assert.Single(delivery.Items).Id, 3m));

        // Act
        var plan = PlanConfirmation(delivery, request, Receiver(delivery), []);

        // Assert
        Assert.Equal(DeliveryStatus.PartiallyDelivered, GetProperty<DeliveryStatus>(plan, "ResultingStatus"));
        Assert.Equal(FixedUtc, GetNullableDateTimeProperty(plan, "CompletedAtUtc"));
        var confirmation = Assert.Single(GetProperty<IReadOnlyList<DeliveryConfirmation>>(plan, "Confirmations"));
        Assert.Equal(1m, confirmation.MissingQuantity);
        Assert.Equal(3m, GetProperty<IReadOnlyDictionary<Guid, decimal>>(plan, "ResultingReceivedQuantities")[delivery.Items.Single().Id]);
    }

    [Fact]
    [Trait("TestCase", "DEL-30")]
    public void DEL30_PlanConfirmation_ZeroReceiptRemainsAwaitingAndHasNoCompletionTime()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(3m, 3m);
        var request = ConfirmationRequest((Assert.Single(delivery.Items).Id, 0m));

        // Act
        var plan = PlanConfirmation(delivery, request, Receiver(delivery), []);

        // Assert
        Assert.Equal(DeliveryStatus.AwaitingConfirmation, GetProperty<DeliveryStatus>(plan, "ResultingStatus"));
        Assert.Null(GetNullableDateTimeProperty(plan, "CompletedAtUtc"));
        Assert.Equal(3m, Assert.Single(GetProperty<IReadOnlyList<DeliveryConfirmation>>(plan, "Confirmations")).MissingQuantity);
    }

    [Fact]
    [Trait("TestCase", "DEL-31")]
    public void DEL31_PlanConfirmation_RejectsReceivedQuantityAbovePickup()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(3m, 2m);
        var request = ConfirmationRequest((Assert.Single(delivery.Items).Id, 2.1m));

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanConfirmation(delivery, request, Receiver(delivery), []));
    }

    [Fact]
    [Trait("TestCase", "DEL-32")]
    public void DEL32_PlanConfirmation_RejectsMissingDuplicateAndInvalidConfirmationItems()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(2m, 2m, secondItem: true);
        var items = delivery.Items.ToList();
        var missingItem = ConfirmationRequest((items[0].Id, 1m));
        var duplicateItem = ConfirmationRequest((items[0].Id, 1m), (items[0].Id, 1m));
        var invalidQuantity = ConfirmationRequest((items[0].Id, -1m), (items[1].Id, 1m));
        var emptyItems = new ConfirmDeliveryRequest { ConfirmationOperationReference = "CONF-01", Items = [] };

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanConfirmation(delivery, missingItem, Receiver(delivery), []));
        Assert.Throws<ValidationException>(() => PlanConfirmation(delivery, duplicateItem, Receiver(delivery), []));
        Assert.Throws<ValidationException>(() => PlanConfirmation(delivery, invalidQuantity, Receiver(delivery), []));
        Assert.Throws<ValidationException>(() => PlanConfirmation(delivery, emptyItems, Receiver(delivery), []));
    }

    [Fact]
    [Trait("TestCase", "DEL-33")]
    public void DEL33_PlanConfirmation_RejectsDuplicateAndRepeatedOperationReferences()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(2m, 2m);
        var item = Assert.Single(delivery.Items);
        var matchingReference = ExistingConfirmation(delivery, item, "  CONF-01  ", 1m, 1m);
        var anotherReference = ExistingConfirmation(delivery, item, "OTHER-REF", 1m, 1m);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanConfirmation(delivery,
            ConfirmationRequest((item.Id, 2m)), Receiver(delivery), [matchingReference]));
        Assert.Throws<InvalidOperationException>(() => PlanConfirmation(delivery,
            ConfirmationRequest((item.Id, 2m)), Receiver(delivery), [anotherReference]));
    }

    [Fact]
    public void DEL43_PlanConfirmation_RejectsUnicodeCaseFoldEquivalentOperationReference()
    {
        var delivery = AwaitingConfirmationDelivery(2m, 2m);
        var item = Assert.Single(delivery.Items);
        var request = ConfirmationRequest((item.Id, 2m));
        request.ConfirmationOperationReference = "konf-01";
        var existing = ExistingConfirmation(delivery, item, "KONF-01", 1m, 1m);

        Assert.Throws<InvalidOperationException>(() => PlanConfirmation(delivery, request, Receiver(delivery), [existing]));
    }

    [Fact]
    [Trait("TestCase", "DEL-34")]
    public void DEL34_PlanConfirmation_RejectsUnauthorizedReceivingActor()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(2m, 2m);
        var item = Assert.Single(delivery.Items);
        var badDelivery = CreateReceiver(Guid.NewGuid(), Guid.NewGuid(), delivery.DestinationReliefHubId!.Value, "ReliefHub", true);
        var unverified = CreateReceiver(Guid.NewGuid(), delivery.Id, delivery.DestinationReliefHubId.Value, "ReliefHub", false);

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => PlanConfirmation(delivery, ConfirmationRequest((item.Id, 2m)), badDelivery, []));
        Assert.Throws<UnauthorizedAccessException>(() => PlanConfirmation(delivery, ConfirmationRequest((item.Id, 2m)), unverified, []));
    }

    [Fact]
    [Trait("TestCase", "DEL-35")]
    public void DEL35_PlanConfirmation_RejectsDestinationIdOrTypeMismatch()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(2m, 2m);
        var item = Assert.Single(delivery.Items);
        var wrongId = CreateReceiver(Guid.NewGuid(), delivery.Id, Guid.NewGuid(), "ReliefHub", true);
        var wrongType = CreateReceiver(Guid.NewGuid(), delivery.Id, delivery.DestinationReliefHubId!.Value, "Shelter", true);

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => PlanConfirmation(delivery, ConfirmationRequest((item.Id, 2m)), wrongId, []));
        Assert.Throws<UnauthorizedAccessException>(() => PlanConfirmation(delivery, ConfirmationRequest((item.Id, 2m)), wrongType, []));
    }

    [Fact]
    [Trait("TestCase", "DEL-36")]
    public void DEL36_AdvanceStatus_RejectsModificationOfTerminalDelivery()
    {
        // Arrange
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Delivered);
        var actor = DeliveryActor(Guid.NewGuid(), delivery, true);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Invoke("AdvanceStatus",
            [typeof(ReliefDelivery), typeof(UpdateDeliveryStatusRequest), InternalType("TrustedDeliveryActor"), typeof(DateTime?)],
            delivery, new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, actor, FixedUtc));
        Assert.Equal(DeliveryStatus.Delivered, delivery.Status);
    }

    [Fact]
    [Trait("TestCase", "DEL-37")]
    public void DEL37_InternalHelpers_RejectEmptyTrustedActorIdentity()
    {
        // Arrange
        var pending = AssignmentDelivery(DeliveryRouteType.DonorToHub);
        var assigneeId = Guid.NewGuid();
        var assigned = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Assigned);
        var assignment = PendingAssignment(assigned, assigneeId);
        var accepted = AcceptedDeliveryWithAssignment();
        var awaiting = AwaitingConfirmationDelivery(1m, 1m);

        // Act / Assert
        Assert.Throws<ArgumentException>(() => Invoke("Assign",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            pending, Guid.Empty, DeliveryActorType.Volunteer, Guid.NewGuid(), TrustedAssignee(Guid.Empty, pending, DeliveryActorType.Volunteer, true), FixedUtc));
        Assert.Throws<ArgumentException>(() => Invoke("RespondAssignment",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryAcceptanceRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            assigned, assignment.Id, new DeliveryAcceptanceRequest { Accept = true }, AssignmentActor(Guid.Empty, assigned, assignment, true), FixedUtc));
        Assert.Throws<ArgumentException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            accepted, PickupRequest(accepted.Items.Single().Id, 1m), AssignmentActor(Guid.Empty, accepted, accepted.Assignments.Single(), true), FixedUtc));
        Assert.Throws<ArgumentException>(() => Invoke("AdvanceStatus",
            [typeof(ReliefDelivery), typeof(UpdateDeliveryStatusRequest), InternalType("TrustedDeliveryActor"), typeof(DateTime?)],
            AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.PickedUp), new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, DeliveryActor(Guid.Empty, pending, true), FixedUtc));
        var receiving = CreateReceiver(Guid.Empty, awaiting.Id, awaiting.DestinationReliefHubId!.Value, "ReliefHub", true);
        Assert.Throws<ArgumentException>(() => PlanConfirmation(awaiting,
            ConfirmationRequest((awaiting.Items.Single().Id, 1m)), receiving, []));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [Trait("TestCase", "DEL-38")]
    public void DEL38_InternalHelpers_RejectNonUtcTimestamps(DateTimeKind kind)
    {
        // Arrange
        var timestamp = DateTime.SpecifyKind(FixedUtc, kind);
        var build = BuildFixture(DeliveryRouteType.DonorToHub);
        var assignmentDelivery = AssignmentDelivery(DeliveryRouteType.DonorToHub);
        var actorId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ArgumentException>(() => BuildDelivery(build, timestamp));
        Assert.Throws<ArgumentException>(() => Invoke("Assign",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryActorType), typeof(Guid), InternalType("TrustedAssignee"), typeof(DateTime?)],
            assignmentDelivery, actorId, DeliveryActorType.Volunteer, Guid.NewGuid(), TrustedAssignee(actorId, assignmentDelivery, DeliveryActorType.Volunteer, true), timestamp));
        var respondDelivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Assigned);
        var respondActor = Guid.NewGuid(); var respondAssignment = PendingAssignment(respondDelivery, respondActor);
        Assert.Throws<ArgumentException>(() => Invoke("RespondAssignment",
            [typeof(ReliefDelivery), typeof(Guid), typeof(DeliveryAcceptanceRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            respondDelivery, respondAssignment.Id, new DeliveryAcceptanceRequest { Accept = true }, AssignmentActor(respondActor, respondDelivery, respondAssignment, true), timestamp));
        var pickup = AcceptedDeliveryWithAssignment();
        Assert.Throws<ArgumentException>(() => Invoke("ConfirmPickup",
            [typeof(ReliefDelivery), typeof(DeliveryPickupRequest), InternalType("TrustedAssignmentActor"), typeof(DateTime?)],
            pickup, PickupRequest(pickup.Items.Single().Id, 1m), ActorForAcceptedDelivery(pickup), timestamp));
        var statusDelivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.PickedUp);
        Assert.Throws<ArgumentException>(() => Invoke("AdvanceStatus",
            [typeof(ReliefDelivery), typeof(UpdateDeliveryStatusRequest), InternalType("TrustedDeliveryActor"), typeof(DateTime?)],
            statusDelivery, new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, DeliveryActor(Guid.NewGuid(), statusDelivery, true), timestamp));
        var confirmationDelivery = AwaitingConfirmationDelivery(1m, 1m);
        Assert.Throws<ArgumentException>(() => PlanConfirmation(confirmationDelivery,
            ConfirmationRequest((confirmationDelivery.Items.Single().Id, 1m)), Receiver(confirmationDelivery), [], timestamp));
    }

    [Fact]
    [Trait("TestCase", "DEL-39")]
    public void DEL39_PlanOperations_DoNotMutateTrustedSourcesOrDeliveryEntities()
    {
        // Arrange
        var build = BuildFixture(DeliveryRouteType.DonorToHub);
        var donationStatus = build.Donation.Status;
        var donationItemQuantity = build.DonationItemSource;
        var builtDelivery = BuildDelivery(build, FixedUtc);
        var confirmationDelivery = AwaitingConfirmationDelivery(4m, 3m);
        var item = Assert.Single(confirmationDelivery.Items);
        var itemSnapshot = (item.PickedUpQuantity, item.ConfirmedReceivedQuantity, confirmationDelivery.Status,
            confirmationDelivery.UpdatedAtUtc, confirmationDelivery.StatusHistory.Count, confirmationDelivery.Confirmations.Count);
        var donationItemSource = build.DonationItemSource;

        // Act
        var plan = PlanConfirmation(confirmationDelivery, ConfirmationRequest((item.Id, 2m)), Receiver(confirmationDelivery), []);

        // Assert
        Assert.Equal(donationStatus, build.Donation.Status);
        Assert.Same(donationItemSource, build.DonationItemSource);
        Assert.Equal(confirmationDelivery.Id, item.DeliveryId);
        Assert.Equal(itemSnapshot, (item.PickedUpQuantity, item.ConfirmedReceivedQuantity, confirmationDelivery.Status,
            confirmationDelivery.UpdatedAtUtc, confirmationDelivery.StatusHistory.Count, confirmationDelivery.Confirmations.Count));
        Assert.Equal(DeliveryStatus.PartiallyDelivered, GetProperty<DeliveryStatus>(plan, "ResultingStatus"));
        Assert.NotEqual(Guid.Empty, builtDelivery.Id);
    }

    [Fact]
    [Trait("TestCase", "DEL-40")]
    public void DEL40_ToResponse_ExcludesInternalActorsAndPrivateNotes()
    {
        // Arrange
        var delivery = AwaitingConfirmationDelivery(2m, 2m);
        var assignedActorId = Guid.NewGuid();
        var assignedById = Guid.NewGuid();
        var confirmingActorId = Guid.NewGuid();
        delivery.CreatedByActorUserId = Guid.NewGuid();
        delivery.Assignments.Add(new DeliveryAssignment
        {
            Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = assignedActorId,
            AssignedByUserId = assignedById, ActorType = DeliveryActorType.Volunteer,
            Status = DeliveryAssignmentStatus.Rejected, RejectionReason = "PRIVATE_ASSIGNMENT_REASON", AssignedAtUtc = FixedUtc
        });
        delivery.StatusHistory.Add(new DeliveryStatusHistory
        {
            Id = Guid.NewGuid(), DeliveryId = delivery.Id, PreviousStatus = DeliveryStatus.Assigned,
            NewStatus = DeliveryStatus.PendingAssignment, ActorUserId = Guid.NewGuid(), Reason = "PRIVATE_HISTORY_REASON", TimestampUtc = FixedUtc
        });
        delivery.Confirmations.Add(new DeliveryConfirmation
        {
            Id = Guid.NewGuid(), DeliveryId = delivery.Id, DeliveryItemId = delivery.Items.Single().Id,
            ConfirmedReceivedQuantity = 1m, MissingQuantity = 1m, ConfirmingActorUserId = confirmingActorId,
            ConfirmationOperationReference = "CONF-PRIVATE", DiscrepancyNotes = "PRIVATE_CONFIRMATION_NOTES", ConfirmedAtUtc = FixedUtc
        });

        // Act
        var response = Invoke<DeliveryResponse>("ToResponse", [typeof(ReliefDelivery)], delivery);
        var json = JsonSerializer.Serialize(response);

        // Assert
        Assert.DoesNotContain(assignedActorId.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(assignedById.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(confirmingActorId.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_ASSIGNMENT_REASON", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_HISTORY_REASON", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_CONFIRMATION_NOTES", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ConfirmationOperationReference", typeof(DeliveryConfirmationResponse).GetProperties().Select(p => p.Name));
        Assert.DoesNotContain("ActorUserId", typeof(DeliveryStatusHistoryResponse).GetProperties().Select(p => p.Name));
    }

    private static void AssertBuiltDelivery(BuildFixtureData fixture, ReliefDelivery delivery, DeliveryRouteType route)
    {
        Assert.NotEqual(Guid.Empty, delivery.Id);
        Assert.Equal(route, delivery.RouteType);
        Assert.Equal(DeliveryStatus.PendingAssignment, delivery.Status);
        Assert.Equal(fixture.CreatorId, delivery.CreatedByActorUserId);
        Assert.Equal(FixedUtc, delivery.CreatedAtUtc);
        Assert.Equal(FixedUtc, delivery.UpdatedAtUtc);
        var item = Assert.Single(delivery.Items);
        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal(delivery.Id, item.DeliveryId);
        Assert.Equal(fixture.Request.Items!.Single().PlannedQuantity, item.PlannedQuantity);
        Assert.Equal(FixedUtc, Assert.Single(delivery.StatusHistory).TimestampUtc);
        Assert.Null(delivery.StatusHistory.Single().PreviousStatus);
    }

    private static BuildFixtureData BuildFixture(DeliveryRouteType route)
    {
        var donationId = Guid.NewGuid();
        var donationItemId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        var sourceItemId = Guid.NewGuid();
        var allocationId = Guid.NewGuid();
        var sourceHubId = Guid.NewGuid();
        var destinationHubId = Guid.NewGuid();
        var shelterId = Guid.NewGuid();
        var reliefRequestId = Guid.NewGuid();
        var creatorId = Guid.NewGuid();
        var donation = new Donation { Id = donationId, DonorUserId = Guid.NewGuid(), Status = DonationStatus.Accepted };
        var transfer = new InventoryTransfer
        {
            Id = transferId, SourceReliefHubId = sourceHubId, DestinationReliefHubId = destinationHubId,
            SourceInventoryItemId = sourceItemId, TransferQuantity = 8m, Status = InventoryTransferStatus.Pending
        };
        var donationSource = CreateInternalRecord("TrustedDeliveryItemSource", "Rice", DonationCategory.Food, "kg", 10m, donationId);
        var inventorySource = CreateInternalRecord("TrustedDeliveryItemSource", "Rice", DonationCategory.Food, "kg", 10m, null);
        var allocationSource = CreateInternalRecord("TrustedDeliveryItemSource", "Rice", DonationCategory.Food, "kg", 10m, null);
        var request = new CreateDeliveryRequest { RouteType = route, Items = [new CreateDeliveryItemRequest { PlannedQuantity = 3m }] };

        switch (route)
        {
            case DeliveryRouteType.DonorToHub:
                request.DonationId = donationId;
                request.DestinationReliefHubId = destinationHubId;
                request.Items![0].DonationItemId = donationItemId;
                break;
            case DeliveryRouteType.DonorToShelter:
                request.DonationId = donationId;
                request.DestinationShelterId = shelterId;
                request.Items![0].DonationItemId = donationItemId;
                break;
            case DeliveryRouteType.HubToHub:
                request.InventoryTransferId = transferId;
                request.SourceReliefHubId = sourceHubId;
                request.DestinationReliefHubId = destinationHubId;
                request.Items![0].InventoryItemId = sourceItemId;
                break;
            case DeliveryRouteType.HubToShelter:
                request.ReliefRequestId = reliefRequestId;
                request.SourceReliefHubId = sourceHubId;
                request.DestinationShelterId = shelterId;
                request.Items![0].InventoryItemId = sourceItemId;
                request.Items[0].InventoryAllocationId = allocationId;
                break;
        }

        var fixture = new BuildFixtureData
        {
            Request = request, Donation = donation, DonationItemId = donationItemId,
            DonationItemSource = donationSource, InventoryItemSource = inventorySource,
            AllocationItemSource = allocationSource, Transfer = transfer, SourceItemId = sourceItemId,
            AllocationId = allocationId, SourceHubId = sourceHubId, DestinationHubId = destinationHubId,
            ShelterId = shelterId, ReliefRequestId = reliefRequestId, CreatorId = creatorId,
            DestinationHubVerificationId = destinationHubId, ShelterVerificationId = shelterId,
            TransferQuantityAlreadyDelivered = 2m, AllocationRemaining = 6m,
            SourceHubEligible = true, DestinationHubEligible = true, ShelterEligible = true,
            AllocationStatus = InventoryAllocationStatus.Allocated
        };
        fixture.Snapshot = CreateSourceSnapshot(fixture);
        return fixture;
    }

    private static object CreateSourceSnapshot(BuildFixtureData fixture)
    {
        var type = InternalType("DeliverySourceSnapshot");
        var snapshot = Activator.CreateInstance(type, nonPublic: true)
            ?? throw new InvalidOperationException("Could not create delivery source snapshot.");
        SetProperty(snapshot, "Donation", fixture.Donation);
        SetProperty(snapshot, "Transfer", fixture.Transfer);
        SetProperty(snapshot, "TransferQuantityAlreadyDelivered", fixture.TransferQuantityAlreadyDelivered);
        SetProperty(snapshot, "VerifiedHubs", InternalList("TrustedHubVerification",
            (fixture.SourceHubId, fixture.SourceHubEligible), (fixture.DestinationHubVerificationId, fixture.DestinationHubEligible)));
        SetProperty(snapshot, "VerifiedShelters", InternalList("TrustedShelterVerification",
            (fixture.ShelterVerificationId, fixture.ShelterEligible)));
        SetProperty(snapshot, "VerifiedAssignees", new HashSet<(Guid, DeliveryActorType, DeliveryRouteType)>());
        SetProperty(snapshot, "DonationItems", InternalDictionary("TrustedDeliveryItemSource", (fixture.DonationItemId, fixture.DonationItemSource)));
        SetProperty(snapshot, "InventoryItems", InternalDictionary("TrustedDeliveryItemSource", (fixture.SourceItemId, fixture.InventoryItemSource)));
        SetProperty(snapshot, "AllocationItems", InternalDictionary("TrustedDeliveryItemSource", (fixture.AllocationId, fixture.AllocationItemSource)));
        var allocation = CreateInternalRecord("TrustedAllocation", fixture.SourceItemId, fixture.SourceHubId,
            fixture.ReliefRequestId, fixture.AllocationStatus, fixture.AllocationRemaining);
        SetProperty(snapshot, "Allocations", InternalDictionary("TrustedAllocation", (fixture.AllocationId, allocation)));
        return snapshot;
    }

    private static ReliefDelivery BuildDelivery(BuildFixtureData fixture, DateTime utcNow)
    {
        fixture.Snapshot = CreateSourceSnapshot(fixture);
        return Invoke<ReliefDelivery>(
            "BuildDelivery", [typeof(CreateDeliveryRequest), InternalType("DeliverySourceSnapshot"), typeof(Guid), typeof(DateTime?)],
            fixture.Request, fixture.Snapshot, fixture.CreatorId, utcNow);
    }

    private static ReliefDelivery AssignmentDelivery(DeliveryRouteType route, DeliveryStatus status = DeliveryStatus.PendingAssignment) => new()
    {
        Id = Guid.NewGuid(), RouteType = route, DonationId = route is DeliveryRouteType.DonorToHub or DeliveryRouteType.DonorToShelter ? Guid.NewGuid() : null,
        SourceReliefHubId = route is DeliveryRouteType.HubToHub or DeliveryRouteType.HubToShelter ? Guid.NewGuid() : null,
        DestinationReliefHubId = route is DeliveryRouteType.DonorToHub or DeliveryRouteType.HubToHub ? Guid.NewGuid() : null,
        DestinationShelterId = route is DeliveryRouteType.DonorToShelter or DeliveryRouteType.HubToShelter ? Guid.NewGuid() : null,
        Status = status, CreatedByActorUserId = Guid.NewGuid(), CreatedAtUtc = FixedUtc, UpdatedAtUtc = FixedUtc,
        Items = [], Assignments = [], StatusHistory = [], Confirmations = []
    };

    private static ReliefDelivery AcceptedDeliveryWithAssignment()
    {
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.Accepted);
        var actorId = Guid.NewGuid();
        delivery.Items.Add(NewDeliveryItem(delivery, 4m));
        delivery.Assignments.Add(new DeliveryAssignment
        {
            Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = actorId,
            ActorType = DeliveryActorType.Volunteer, Status = DeliveryAssignmentStatus.Accepted, AssignedAtUtc = FixedUtc.AddMinutes(-1)
        });
        return delivery;
    }

    private static ReliefDelivery AwaitingConfirmationDelivery(decimal planned, decimal pickedUp, bool secondItem = false)
    {
        var delivery = AssignmentDelivery(DeliveryRouteType.DonorToHub, DeliveryStatus.AwaitingConfirmation);
        delivery.Items.Add(NewDeliveryItem(delivery, planned, pickedUp));
        if (secondItem) delivery.Items.Add(NewDeliveryItem(delivery, planned, pickedUp));
        return delivery;
    }

    private static DeliveryItem NewDeliveryItem(ReliefDelivery delivery, decimal planned, decimal pickedUp = 0m) => new()
    {
        Id = Guid.NewGuid(), DeliveryId = delivery.Id, DonationItemId = Guid.NewGuid(),
        Name = "Rice", Category = DonationCategory.Food, UnitOfMeasurement = "kg",
        PlannedQuantity = planned, PickedUpQuantity = pickedUp
    };

    private static DeliveryAssignment PendingAssignment(ReliefDelivery delivery, Guid actorId)
    {
        var assignment = new DeliveryAssignment
        {
            Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = actorId,
            ActorType = DeliveryActorType.Volunteer, AssignedByUserId = Guid.NewGuid(),
            Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = FixedUtc.AddMinutes(-1)
        };
        delivery.Assignments.Add(assignment);
        return assignment;
    }

    private static object AssignmentActor(Guid actorId, ReliefDelivery delivery, DeliveryAssignment assignment, bool routeEligible) =>
        CreateInternalRecord("TrustedAssignmentActor", actorId, delivery.Id, assignment.Id, routeEligible);

    private static object ActorForAcceptedDelivery(ReliefDelivery delivery)
    {
        var assignment = delivery.Assignments.Single();
        return AssignmentActor(assignment.AssignedActorUserId, delivery, assignment, true);
    }

    private static object TrustedAssignee(Guid actorId, ReliefDelivery delivery, DeliveryActorType type, bool routeEligible,
        Guid? donationId = null, Guid? donationOwnerId = null) =>
        CreateInternalRecord("TrustedAssignee", actorId, delivery.Id, type, routeEligible, donationId, donationOwnerId);

    private static object DeliveryActor(Guid actorId, ReliefDelivery delivery, bool authorized) =>
        CreateInternalRecord("TrustedDeliveryActor", actorId, delivery.Id, authorized);

    private static object Receiver(ReliefDelivery delivery) => CreateReceiver(
        Guid.NewGuid(), delivery.Id, delivery.DestinationReliefHubId ?? delivery.DestinationShelterId!.Value,
        delivery.DestinationReliefHubId.HasValue ? "ReliefHub" : "Shelter", true);

    private static object CreateReceiver(Guid actorId, Guid deliveryId, Guid destinationId, string destinationType, bool verified)
    {
        var enumType = InternalType("DeliveryDestinationType");
        var parsedType = Enum.Parse(enumType, destinationType);
        return CreateInternalRecord("TrustedReceivingActor", actorId, deliveryId, destinationId, parsedType, verified);
    }

    private static DeliveryPickupRequest PickupRequest(Guid itemId, decimal quantity) => new()
    {
        Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = quantity }]
    };

    private static ConfirmDeliveryRequest ConfirmationRequest(params (Guid ItemId, decimal Quantity)[] entries) => new()
    {
        ConfirmationOperationReference = "CONF-01",
        Items = entries.Select(entry => new DeliveryConfirmationItemRequest
        {
            DeliveryItemId = entry.ItemId, ConfirmedReceivedQuantity = entry.Quantity
        }).ToList()
    };

    private static DeliveryConfirmation ExistingConfirmation(ReliefDelivery delivery, DeliveryItem item, string reference, decimal received, decimal missing) => new()
    {
        Id = Guid.NewGuid(), DeliveryId = delivery.Id, DeliveryItemId = item.Id,
        ConfirmedReceivedQuantity = received, MissingQuantity = missing, ConfirmingActorUserId = Guid.NewGuid(),
        ConfirmationOperationReference = reference, ConfirmedAtUtc = FixedUtc.AddMinutes(-1)
    };

    private static object PlanConfirmation(ReliefDelivery delivery, ConfirmDeliveryRequest request, object verification,
        IEnumerable<DeliveryConfirmation> known, DateTime? utcNow = null) => Invoke(
        "PlanConfirmation",
        [typeof(ReliefDelivery), typeof(ConfirmDeliveryRequest), InternalType("TrustedReceivingActor"), typeof(IEnumerable<DeliveryConfirmation>), typeof(DateTime?)],
        delivery, request, verification, known, utcNow ?? FixedUtc)
        ?? throw new InvalidOperationException("Confirmation planning returned null.");

    private static object CreateInternalRecord(string name, params object?[] args)
    {
        var type = InternalType(name);
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters().Length == args.Length);
        return constructor.Invoke(args);
    }

    private static object InternalList<T>(string recordName, params T[] rows)
    {
        var elementType = InternalType(recordName);
        var listType = typeof(List<>).MakeGenericType(elementType);
        var list = (IList)(Activator.CreateInstance(listType)
            ?? throw new InvalidOperationException($"Could not create {recordName} list."));
        foreach (var row in rows)
        {
            var values = row switch
            {
                ValueTuple<Guid, bool> pair => new object?[] { pair.Item1, pair.Item2 },
                _ => throw new InvalidOperationException("Unsupported trusted record row.")
            };
            list.Add(CreateInternalRecord(recordName, values));
        }
        return list;
    }

    private static object InternalDictionary(string valueTypeName, params (Guid Key, object Value)[] entries)
    {
        var dictionaryType = typeof(Dictionary<,>).MakeGenericType(typeof(Guid), InternalType(valueTypeName));
        var dictionary = (IDictionary)(Activator.CreateInstance(dictionaryType)
            ?? throw new InvalidOperationException($"Could not create {valueTypeName} dictionary."));
        foreach (var (key, value) in entries) dictionary.Add(key, value);
        return dictionary;
    }

    private static Type InternalType(string name) => ApiAssembly.GetType(ReliefNamespace + name, throwOnError: true)!;

    private static void SetProperty(object instance, string name, object? value)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        property.SetValue(instance, value);
    }

    private static T GetProperty<T>(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        return (T)(property.GetValue(instance) ?? throw new InvalidOperationException($"{name} was null."));
    }

    private static DateTime? GetNullableDateTimeProperty(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        return (DateTime?)property.GetValue(instance);
    }

    private static object? Invoke(string name, Type[] parameterTypes, params object?[] arguments)
    {
        var method = typeof(DeliveryService).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: parameterTypes, modifiers: null)
            ?? throw new MissingMethodException(typeof(DeliveryService).FullName, name);
        try { return method.Invoke(null, arguments); }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static T Invoke<T>(string name, Type[] parameterTypes, params object?[] arguments) =>
        (T)(Invoke(name, parameterTypes, arguments) ?? throw new InvalidOperationException($"{name} returned null."));

    private sealed class BuildFixtureData
    {
        public required CreateDeliveryRequest Request { get; init; }
        public required Donation Donation { get; init; }
        public required Guid DonationItemId { get; init; }
        public required object DonationItemSource { get; set; }
        public required object InventoryItemSource { get; init; }
        public required object AllocationItemSource { get; init; }
        public required InventoryTransfer? Transfer { get; init; }
        public required Guid SourceItemId { get; init; }
        public required Guid AllocationId { get; init; }
        public required Guid SourceHubId { get; init; }
        public required Guid DestinationHubId { get; init; }
        public required Guid ShelterId { get; init; }
        public required Guid ReliefRequestId { get; init; }
        public required Guid CreatorId { get; init; }
        public object Snapshot { get; set; } = null!;
        public required Guid DestinationHubVerificationId { get; set; }
        public required Guid ShelterVerificationId { get; set; }
        public decimal TransferQuantityAlreadyDelivered { get; set; }
        public decimal AllocationRemaining { get; set; }
        public bool SourceHubEligible { get; set; }
        public bool DestinationHubEligible { get; set; }
        public bool ShelterEligible { get; set; }
        public InventoryAllocationStatus AllocationStatus { get; set; }
    }
}

using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Xunit;

namespace Aran.UnitTests;

public sealed class InventoryServiceTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Type VerifiedRequestType = typeof(InventoryService).Assembly.GetType(
        "Aran.Api.Modules.RescueLink.Relief.VerifiedReliefRequest", throwOnError: true)!;

    [Fact]
    [Trait("TestCase", "INV-01")]
    public void INV01_BuildHub_CreatesTrimmedActiveHubWithGeneratedIdAndUtcTimestamps()
    {
        // Arrange
        var request = ValidHubRequest();

        // Act
        var hub = BuildHub(request, FixedUtc);

        // Assert
        Assert.NotEqual(Guid.Empty, hub.Id);
        Assert.Equal("Central Hub", hub.Name);
        Assert.Equal("Main Street", hub.Address);
        Assert.Equal("Colombo", hub.District);
        Assert.Equal(6.9m, hub.Latitude);
        Assert.Equal(79.8m, hub.Longitude);
        Assert.Equal("Contact Person", hub.ContactName);
        Assert.Equal("+94770000001", hub.ContactPhone);
        Assert.Equal("hub@example.test", hub.ContactEmail);
        Assert.True(hub.IsActive);
        Assert.Equal(FixedUtc, hub.CreatedAtUtc);
        Assert.Equal(FixedUtc, hub.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "INV-02")]
    public void INV02_BuildHub_RejectsMissingOrInvalidRequiredDetails()
    {
        // Arrange
        var missingName = ValidHubRequest(); missingName.Name = " ";
        var missingAddress = ValidHubRequest(); missingAddress.Address = "";
        var missingDistrict = ValidHubRequest(); missingDistrict.District = "\t";
        var invalidPhone = ValidHubRequest(); invalidPhone.ContactPhone = "not a phone";
        var invalidEmail = ValidHubRequest(); invalidEmail.ContactEmail = "not an email";

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildHub(missingName, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(missingAddress, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(missingDistrict, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(invalidPhone, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(invalidEmail, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-03")]
    public void INV03_BuildHub_RejectsIncompleteAndOutOfRangeCoordinatePairs()
    {
        // Arrange
        var latitudeOnly = ValidHubRequest(); latitudeOnly.Latitude = 6.9m; latitudeOnly.Longitude = null;
        var longitudeOnly = ValidHubRequest(); longitudeOnly.Latitude = null; longitudeOnly.Longitude = 79.8m;
        var badLatitude = ValidHubRequest(); badLatitude.Latitude = 90.01m; badLatitude.Longitude = 79.8m;
        var badLongitude = ValidHubRequest(); badLongitude.Latitude = 6.9m; badLongitude.Longitude = -180.01m;
        var coordinatesAbsent = ValidHubRequest(); coordinatesAbsent.Latitude = null; coordinatesAbsent.Longitude = null;
        var zeroCoordinates = ValidHubRequest(); zeroCoordinates.Latitude = 0m; zeroCoordinates.Longitude = 0m;
        var lowerBoundaries = ValidHubRequest(); lowerBoundaries.Latitude = -90m; lowerBoundaries.Longitude = -180m;
        var upperBoundaries = ValidHubRequest(); upperBoundaries.Latitude = 90m; upperBoundaries.Longitude = 180m;
        var invalidUpdate = ValidHubReplacement(); invalidUpdate.Latitude = 6.9m; invalidUpdate.Longitude = null;

        // Act / Assert
        Assert.Throws<ValidationException>(() => BuildHub(latitudeOnly, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(longitudeOnly, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(badLatitude, FixedUtc));
        Assert.Throws<ValidationException>(() => BuildHub(badLongitude, FixedUtc));
        Assert.Null(BuildHub(coordinatesAbsent, FixedUtc).Latitude);
        Assert.Equal(0m, BuildHub(zeroCoordinates, FixedUtc).Latitude);
        Assert.Equal(-90m, BuildHub(lowerBoundaries, FixedUtc).Latitude);
        Assert.Equal(180m, BuildHub(upperBoundaries, FixedUtc).Longitude);
        Assert.Throws<ValidationException>(() => ReplaceHub(ExistingHub(), invalidUpdate, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-04")]
    public void INV04_ReplaceHub_ReplacesRequiredAndOptionalFieldsAndUpdatesTimestamp()
    {
        // Arrange
        var hub = ExistingHub();
        var originalId = hub.Id;
        var originalCreatedAt = hub.CreatedAtUtc;
        var request = new UpdateReliefHubRequest
        {
            Name = " Replacement Hub ", Address = " Replacement Address ", District = " Galle ",
            Latitude = null, Longitude = null, ContactName = " New Contact ",
            ContactPhone = null, ContactEmail = null, IsActive = false
        };

        // Act
        ReplaceHub(hub, request, FixedUtc);

        // Assert
        Assert.Equal(originalId, hub.Id);
        Assert.Equal(originalCreatedAt, hub.CreatedAtUtc);
        Assert.Equal("Replacement Hub", hub.Name);
        Assert.Equal("Replacement Address", hub.Address);
        Assert.Equal("Galle", hub.District);
        Assert.Null(hub.Latitude);
        Assert.Null(hub.Longitude);
        Assert.Equal("New Contact", hub.ContactName);
        Assert.Null(hub.ContactPhone);
        Assert.Null(hub.ContactEmail);
        Assert.False(hub.IsActive);
        Assert.Equal(FixedUtc, hub.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "INV-05")]
    public void INV05_ToResponse_ExcludesHubAddressContactAndCoordinates()
    {
        // Arrange
        var hub = ExistingHub();
        hub.Address = "PRIVATE_HUB_ADDRESS";
        hub.ContactName = "PRIVATE_CONTACT_NAME";
        hub.ContactPhone = "PRIVATE_CONTACT_PHONE";
        hub.ContactEmail = "private-hub@example.test";
        hub.Latitude = 6.9123m;
        hub.Longitude = 79.8123m;

        // Act
        var response = Invoke<ReliefHubResponse>("ToResponse", [typeof(ReliefHub)], hub);
        var json = JsonSerializer.Serialize(response);

        // Assert
        Assert.DoesNotContain("PRIVATE_HUB_ADDRESS", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_CONTACT_NAME", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_CONTACT_PHONE", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private-hub@example.test", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Latitude", typeof(ReliefHubResponse).GetProperties().Select(property => property.Name));
        Assert.DoesNotContain("Longitude", typeof(ReliefHubResponse).GetProperties().Select(property => property.Name));
        Assert.DoesNotContain("Address", typeof(ReliefHubResponse).GetProperties().Select(property => property.Name));
        Assert.DoesNotContain("ContactEmail", typeof(ReliefHubResponse).GetProperties().Select(property => property.Name));
    }

    [Fact]
    [Trait("TestCase", "INV-06")]
    public void INV06_PlanPhysicalReceipt_CreatesReceiptAndTransactionWithoutMutatingStock()
    {
        // Arrange
        var fixture = ReceiptFixture();
        var before = Snapshot(fixture.InventoryItem);

        // Act
        var plan = PlanReceipt(fixture, FixedUtc);
        var receipt = GetProperty<InventoryReceipt>(plan, "Receipt");
        var transaction = GetProperty<InventoryTransaction>(plan, "Transaction");

        // Assert
        Assert.NotEqual(Guid.Empty, receipt.Id);
        Assert.Equal(fixture.Hub.Id, receipt.ReliefHubId);
        Assert.Equal(fixture.InventoryItem.Id, receipt.InventoryItemId);
        Assert.Equal(fixture.Donation.Id, receipt.DonationId);
        Assert.Equal(fixture.DonationItem.Id, receipt.DonationItemId);
        Assert.Equal(2m, receipt.ReceivedQuantity);
        Assert.Equal("RCPT-01", receipt.ReceiptOperationReference);
        Assert.Equal(FixedUtc, receipt.ReceivedAtUtc);
        Assert.Equal(12m, GetProperty<decimal>(plan, "AvailableAfter"));
        Assert.Equal(2m, GetProperty<decimal>(plan, "ReservedAfter"));
        Assert.Equal(4m, GetProperty<decimal>(plan, "DistributedAfter"));
        Assert.Equal(before, Snapshot(fixture.InventoryItem));
        Assert.Equal(InventoryTransactionType.Receipt, transaction.Type);
        Assert.Equal(10m, transaction.AvailableQuantityBefore);
        Assert.Equal(12m, transaction.AvailableQuantityAfter);
        Assert.Equal(2m, transaction.ReservedQuantityBefore);
        Assert.Equal(2m, transaction.ReservedQuantityAfter);
        Assert.Equal(4m, transaction.DistributedQuantityBefore);
        Assert.Equal(4m, transaction.DistributedQuantityAfter);
        Assert.Equal("RCPT-01", transaction.RelatedOperationReference);
    }

    [Fact]
    [Trait("TestCase", "INV-07")]
    public void INV07_PlanPhysicalReceipt_RejectsInactiveHub()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.Hub.IsActive = false;

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-08")]
    public void INV08_PlanPhysicalReceipt_RejectsMismatchedDonationId()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.Request.DonationId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-09")]
    public void INV09_PlanPhysicalReceipt_RejectsMismatchedDonationItemIdentityOrOwnership()
    {
        // Arrange
        var requestMismatch = ReceiptFixture();
        requestMismatch.Request.DonationItemId = Guid.NewGuid();
        var ownershipMismatch = ReceiptFixture();
        ownershipMismatch.DonationItem.DonationId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanReceipt(requestMismatch, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanReceipt(ownershipMismatch, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-10")]
    public void INV10_PlanPhysicalReceipt_RejectsIneligibleDonationStatus()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.Donation.Status = DonationStatus.Pending;

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-11")]
    public void INV11_PlanPhysicalReceipt_RejectsMismatchedCategoryNameUnitAndHub()
    {
        // Arrange
        var categoryMismatch = ReceiptFixture(); categoryMismatch.InventoryItem.Category = DonationCategory.Clothing;
        var nameMismatch = ReceiptFixture(); nameMismatch.InventoryItem.Name = "Beans";
        var unitMismatch = ReceiptFixture(); unitMismatch.InventoryItem.UnitOfMeasurement = "bag";
        var hubMismatch = ReceiptFixture(); hubMismatch.InventoryItem.ReliefHubId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanReceipt(categoryMismatch, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanReceipt(nameMismatch, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanReceipt(unitMismatch, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanReceipt(hubMismatch, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-12")]
    public void INV12_PlanPhysicalReceipt_RejectsDuplicateOperationReference()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.TrustedReceipts.Add(ExistingReceipt(fixture, "RCPT-01", 1m));

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-13")]
    public void INV13_PlanPhysicalReceipt_RejectsTrimmedCaseInsensitiveEquivalentReference()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.Request.ReceiptOperationReference = "  receipt-01  ";
        fixture.TrustedReceipts.Add(ExistingReceipt(fixture, "RECEIPT-01", 1m));

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    public void INV33_PlanPhysicalReceipt_RejectsUnicodeCaseFoldEquivalentReferenceAndPersistsCanonicalKey()
    {
        var fixture = ReceiptFixture();
        fixture.Request.ReceiptOperationReference = "  key-rcpt-01  ";
        fixture.TrustedReceipts.Add(ExistingReceipt(fixture, "KEY-RCPT-01", 1m));

        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));

        fixture.TrustedReceipts.Clear();
        var plan = PlanReceipt(fixture, FixedUtc);
        var receipt = GetProperty<InventoryReceipt>(plan, "Receipt");
        var expected = Aran.Api.Common.OperationReferenceNormalizer.Normalize("  key-rcpt-01  ");
        Assert.Equal(expected.Value, receipt.ReceiptOperationReference);
        Assert.Equal(expected.CanonicalKey, receipt.ReceiptOperationReferenceKey);
    }

    [Fact]
    [Trait("TestCase", "INV-14")]
    public void INV14_PlanPhysicalReceipt_RejectsReceiptExceedingDonatedQuantity()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.Request.ReceivedQuantity = fixture.DonationItem.Quantity + 0.1m;

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-15")]
    public void INV15_PlanPhysicalReceipt_CountsCumulativeReceiptsAcrossDifferentHubs()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.DonationItem.Quantity = 10m;
        fixture.Request.ReceivedQuantity = 6m;
        var receiptAtOtherHub = ExistingReceipt(fixture, "OTHER-HUB-RECEIPT", 4m);
        receiptAtOtherHub.ReliefHubId = Guid.NewGuid();
        receiptAtOtherHub.InventoryItemId = Guid.NewGuid();
        fixture.TrustedReceipts.Add(receiptAtOtherHub);

        // Act
        var plan = PlanReceipt(fixture, FixedUtc);

        // Assert
        Assert.Equal(6m, GetProperty<InventoryReceipt>(plan, "Receipt").ReceivedQuantity);
        Assert.Equal(16m, GetProperty<decimal>(plan, "AvailableAfter"));
    }

    [Theory]
    [InlineData("available")]
    [InlineData("reserved")]
    [InlineData("distributed")]
    [Trait("TestCase", "INV-16")]
    public void INV16_PlanPhysicalReceipt_RejectsNegativeStartingBalance(string balance)
    {
        // Arrange
        var fixture = ReceiptFixture();
        SetBalance(fixture.InventoryItem, balance, -1m);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-17")]
    public void INV17_PlanPhysicalReceipt_RejectsNegativeRelevantHistoricalReceipt()
    {
        // Arrange
        var fixture = ReceiptFixture();
        fixture.TrustedReceipts.Add(ExistingReceipt(fixture, "HIST-NEGATIVE", -0.5m));

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-18")]
    public void INV18_PlanAllocation_CreatesAllocationAndConservesStock()
    {
        // Arrange
        var fixture = AllocationFixture();
        var before = Snapshot(fixture.InventoryItem);

        // Act
        var plan = PlanAllocation(fixture, FixedUtc);
        var allocation = GetProperty<InventoryAllocation>(plan, "Allocation");
        var transaction = GetProperty<InventoryTransaction>(plan, "Transaction");

        // Assert
        Assert.NotEqual(Guid.Empty, allocation.Id);
        Assert.Equal(fixture.InventoryItem.Id, allocation.InventoryItemId);
        Assert.Equal(fixture.Request.ReliefRequestId!.Value, allocation.ReliefRequestId);
        Assert.Equal(fixture.Request.Quantity, allocation.AllocatedQuantity);
        Assert.Equal(InventoryAllocationStatus.Allocated, allocation.Status);
        Assert.Equal(fixture.ActorId, allocation.AllocatingActorUserId);
        Assert.Equal(FixedUtc, allocation.CreatedAtUtc);
        Assert.Equal(FixedUtc, allocation.UpdatedAtUtc);
        Assert.Equal(7m, GetProperty<decimal>(plan, "AvailableAfter"));
        Assert.Equal(5m, GetProperty<decimal>(plan, "ReservedAfter"));
        Assert.Equal(4m, GetProperty<decimal>(plan, "DistributedAfter"));
        Assert.Equal(before, Snapshot(fixture.InventoryItem));
        Assert.Equal(InventoryTransactionType.Allocation, transaction.Type);
    }

    [Fact]
    [Trait("TestCase", "INV-19")]
    public void INV19_PlanAllocation_RejectsUnapprovedReliefRequest()
    {
        // Arrange
        var fixture = AllocationFixture(isApproved: false);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanAllocation(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-20")]
    public void INV20_PlanAllocation_RejectsMismatchedVerifiedReliefRequestId()
    {
        // Arrange
        var fixture = AllocationFixture();
        fixture.Verification = CreateVerifiedRequest(Guid.NewGuid(), isApproved: true);

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanAllocation(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-21")]
    public void INV21_PlanAllocation_RejectsQuantityAboveAvailableStock()
    {
        // Arrange
        var fixture = AllocationFixture();
        fixture.Request.Quantity = fixture.InventoryItem.AvailableQuantity + 0.1m;

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanAllocation(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-22")]
    public void INV22_PlanAllocation_PreservesAvailableReservedDistributedStockTotal()
    {
        // Arrange
        var fixture = AllocationFixture();
        var stockBefore = fixture.InventoryItem.AvailableQuantity + fixture.InventoryItem.ReservedQuantity + fixture.InventoryItem.DistributedQuantity;

        // Act
        var plan = PlanAllocation(fixture, FixedUtc);

        // Assert
        var stockAfter = GetProperty<decimal>(plan, "AvailableAfter") + GetProperty<decimal>(plan, "ReservedAfter") + GetProperty<decimal>(plan, "DistributedAfter");
        Assert.Equal(stockBefore, stockAfter);
        Assert.Equal(fixture.InventoryItem.DistributedQuantity, GetProperty<decimal>(plan, "DistributedAfter"));
    }

    [Fact]
    [Trait("TestCase", "INV-23")]
    public void INV23_PlanTransfer_CreatesPendingTransferWithCorrectReferences()
    {
        // Arrange
        var fixture = TransferFixture();

        // Act
        var transfer = PlanTransfer(fixture, FixedUtc);

        // Assert
        Assert.NotEqual(Guid.Empty, transfer.Id);
        Assert.Equal(fixture.SourceHub.Id, transfer.SourceReliefHubId);
        Assert.Equal(fixture.DestinationHub.Id, transfer.DestinationReliefHubId);
        Assert.Equal(fixture.SourceItem.Id, transfer.SourceInventoryItemId);
        Assert.Null(transfer.DestinationInventoryItemId);
        Assert.Equal(fixture.Request.Quantity, transfer.TransferQuantity);
        Assert.Equal(InventoryTransferStatus.Pending, transfer.Status);
        Assert.Equal(fixture.ActorId, transfer.InitiatingActorUserId);
        Assert.Equal(FixedUtc, transfer.CreatedAtUtc);
        Assert.Equal(FixedUtc, transfer.UpdatedAtUtc);
        Assert.Null(transfer.ReceivedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "INV-24")]
    public void INV24_PlanTransfer_RejectsIdenticalRequestedHubs()
    {
        // Arrange
        var fixture = TransferFixture();
        fixture.Request.DestinationReliefHubId = fixture.Request.SourceReliefHubId;
        fixture.DestinationHub = fixture.SourceHub;

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanTransfer(fixture, FixedUtc));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Trait("TestCase", "INV-25")]
    public void INV25_PlanTransfer_RejectsAnInactiveSourceOrDestinationHub(bool sourceActive, bool destinationActive)
    {
        // Arrange
        var fixture = TransferFixture();
        fixture.SourceHub.IsActive = sourceActive;
        fixture.DestinationHub.IsActive = destinationActive;

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanTransfer(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-26")]
    public void INV26_PlanTransfer_RejectsWrongSourceInventoryOrHubRelationship()
    {
        // Arrange
        var wrongItemId = TransferFixture();
        wrongItemId.Request.SourceInventoryItemId = Guid.NewGuid();
        var wrongHubOwnership = TransferFixture();
        wrongHubOwnership.SourceItem.ReliefHubId = Guid.NewGuid();
        var wrongSourceHubId = TransferFixture();
        wrongSourceHubId.SourceHub.Id = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => PlanTransfer(wrongItemId, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanTransfer(wrongHubOwnership, FixedUtc));
        Assert.Throws<ValidationException>(() => PlanTransfer(wrongSourceHubId, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "INV-27")]
    public void INV27_PlanTransfer_DoesNotMutateInventoryBalances()
    {
        // Arrange
        var fixture = TransferFixture();
        var before = Snapshot(fixture.SourceItem);

        // Act
        var transfer = PlanTransfer(fixture, FixedUtc);

        // Assert
        Assert.Equal(InventoryTransferStatus.Pending, transfer.Status);
        Assert.Equal(before, Snapshot(fixture.SourceItem));
        Assert.Equal(10m, fixture.SourceItem.AvailableQuantity);
        Assert.Equal(2m, fixture.SourceItem.ReservedQuantity);
        Assert.Equal(4m, fixture.SourceItem.DistributedQuantity);
    }

    [Fact]
    [Trait("TestCase", "INV-28")]
    public void INV28_PlanningHelpers_RejectEmptyTrustedActorIds()
    {
        // Arrange
        var receipt = ReceiptFixture();
        var allocation = AllocationFixture();
        var transfer = TransferFixture();
        receipt.ActorId = Guid.Empty;
        allocation.ActorId = Guid.Empty;
        transfer.ActorId = Guid.Empty;

        // Act / Assert
        Assert.Throws<ArgumentException>(() => PlanReceipt(receipt, FixedUtc));
        Assert.Throws<ArgumentException>(() => PlanAllocation(allocation, FixedUtc));
        Assert.Throws<ArgumentException>(() => PlanTransfer(transfer, FixedUtc));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [Trait("TestCase", "INV-29")]
    public void INV29_PlanningHelpers_RejectNonUtcTimestamps(DateTimeKind kind)
    {
        // Arrange
        var timestamp = DateTime.SpecifyKind(FixedUtc, kind);
        var hubRequest = ValidHubRequest();
        var replacementHub = ExistingHub();
        var replacementRequest = ValidHubReplacement();
        var receipt = ReceiptFixture();
        var allocation = AllocationFixture();
        var transfer = TransferFixture();
        var originalHub = (replacementHub.Name, replacementHub.Address, replacementHub.District,
            replacementHub.IsActive, replacementHub.UpdatedAtUtc);
        var receiptBalances = Snapshot(receipt.InventoryItem);
        var allocationBalances = Snapshot(allocation.InventoryItem);
        var transferBalances = Snapshot(transfer.SourceItem);

        // Act / Assert
        Assert.Throws<ArgumentException>(() => BuildHub(hubRequest, timestamp));
        Assert.Throws<ArgumentException>(() => ReplaceHub(replacementHub, replacementRequest, timestamp));
        Assert.Throws<ArgumentException>(() => PlanReceipt(receipt, timestamp));
        Assert.Throws<ArgumentException>(() => PlanAllocation(allocation, timestamp));
        Assert.Throws<ArgumentException>(() => PlanTransfer(transfer, timestamp));
        Assert.Equal(originalHub, (replacementHub.Name, replacementHub.Address, replacementHub.District,
            replacementHub.IsActive, replacementHub.UpdatedAtUtc));
        Assert.Equal(receiptBalances, Snapshot(receipt.InventoryItem));
        Assert.Equal(allocationBalances, Snapshot(allocation.InventoryItem));
        Assert.Equal(transferBalances, Snapshot(transfer.SourceItem));
    }

    [Fact]
    [Trait("TestCase", "INV-30")]
    public void INV30_TransactionPlans_RecordAccurateSnapshotsAndOperationDetails()
    {
        // Arrange
        var receipt = ReceiptFixture();
        var allocation = AllocationFixture();

        // Act
        var receiptPlan = PlanReceipt(receipt, FixedUtc);
        var receiptTransaction = GetProperty<InventoryTransaction>(receiptPlan, "Transaction");
        var allocationPlan = PlanAllocation(allocation, FixedUtc);
        var allocationTransaction = GetProperty<InventoryTransaction>(allocationPlan, "Transaction");

        // Assert
        AssertTransaction(receiptTransaction, receipt.InventoryItem, InventoryTransactionType.Receipt,
            2m, 10m, 2m, 4m, 12m, 2m, 4m, "RCPT-01", receipt.ActorId);
        AssertTransaction(allocationTransaction, allocation.InventoryItem, InventoryTransactionType.Allocation,
            3m, 10m, 2m, 4m, 7m, 5m, 4m, allocation.OperationReference, allocation.ActorId);
    }

    [Fact]
    [Trait("TestCase", "INV-31")]
    public void INV31_PlanPhysicalReceipt_ReportsMalformedHistoricalReferencesWithoutBlockingUnrelatedReceipts()
    {
        // Arrange
        var fixture = ReceiptFixture();
        var blankReference = ExistingReceipt(fixture, " \t ", 1m);
        var overlengthReference = ExistingReceipt(fixture, new string('X', 129), 1m);
        var otherDonation = Guid.NewGuid();
        blankReference.DonationId = otherDonation;
        blankReference.DonationItemId = Guid.NewGuid();
        overlengthReference.DonationId = otherDonation;
        overlengthReference.DonationItemId = Guid.NewGuid();
        fixture.TrustedReceipts.AddRange([blankReference, overlengthReference]);

        // Act
        var plan = PlanReceipt(fixture, FixedUtc);
        var malformedIds = GetProperty<IReadOnlyList<Guid>>(plan, "MalformedHistoricalReceiptIds");

        // Assert
        Assert.Equal(2, GetProperty<InventoryReceipt>(plan, "Receipt").ReceivedQuantity);
        Assert.Contains(blankReference.Id, malformedIds);
        Assert.Contains(overlengthReference.Id, malformedIds);
    }

    [Fact]
    [Trait("TestCase", "INV-32")]
    public void INV32_PlanPhysicalReceipt_StillRejectsAnOverlengthHistoricalReferenceThatMatchesAfterTrim()
    {
        // Arrange
        var fixture = ReceiptFixture();
        var matchingLegacyReference = ExistingReceipt(fixture,
            $" RCPT-01{new string(' ', 121)}", 1m);
        Assert.True(matchingLegacyReference.ReceiptOperationReference.Length > 128);
        fixture.TrustedReceipts.Add(matchingLegacyReference);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => PlanReceipt(fixture, FixedUtc));
    }

    private static CreateReliefHubRequest ValidHubRequest() => new()
    {
        Name = " Central Hub ", Address = " Main Street ", District = " Colombo ",
        Latitude = 6.9m, Longitude = 79.8m, ContactName = " Contact Person ",
        ContactPhone = "+94770000001", ContactEmail = "hub@example.test"
    };

    private static UpdateReliefHubRequest ValidHubReplacement() => new()
    {
        Name = "Replacement", Address = "Replacement Address", District = "Galle", IsActive = true
    };

    private static ReliefHub ExistingHub() => new()
    {
        Id = Guid.NewGuid(), Name = "Old Hub", Address = "Old Address", District = "Colombo",
        Latitude = 6.9m, Longitude = 79.8m, ContactName = "Old Contact",
        ContactPhone = "+94770000003", ContactEmail = "old@example.test", IsActive = true,
        CreatedAtUtc = FixedUtc.AddDays(-1), UpdatedAtUtc = FixedUtc.AddHours(-1)
    };

    private static ReceiptFixtureData ReceiptFixture()
    {
        var hub = ExistingHub();
        var donationId = Guid.NewGuid();
        var donationItem = new DonationItem
        {
            Id = Guid.NewGuid(), DonationId = donationId, Category = DonationCategory.Food,
            Name = "Rice", Quantity = 20m, UnitOfMeasurement = "kg", Description = "Synthetic item"
        };
        var donation = new Donation
        {
            Id = donationId, DonorUserId = Guid.NewGuid(), Status = DonationStatus.Accepted,
            Items = [donationItem]
        };
        var inventoryItem = NewInventoryItem(hub.Id);
        return new ReceiptFixtureData
        {
            Request = new CreateInventoryReceiptRequest
            {
                ReliefHubId = hub.Id, DonationId = donation.Id, DonationItemId = donationItem.Id,
                ReceivedQuantity = 2m, ReceiptOperationReference = "  RCPT-01  "
            },
            Hub = hub, InventoryItem = inventoryItem, Donation = donation, DonationItem = donationItem,
            TrustedReceipts = [], ActorId = Guid.NewGuid()
        };
    }

    private static AllocationFixtureData AllocationFixture(bool isApproved = true)
    {
        var hub = ExistingHub();
        var inventoryItem = NewInventoryItem(hub.Id);
        var reliefRequestId = Guid.NewGuid();
        return new AllocationFixtureData
        {
            Request = new CreateInventoryAllocationRequest
            {
                InventoryItemId = inventoryItem.Id, ReliefRequestId = reliefRequestId, Quantity = 3m
            },
            InventoryItem = inventoryItem, Hub = hub, ReliefRequestId = reliefRequestId,
            Verification = CreateVerifiedRequest(reliefRequestId, isApproved),
            ActorId = Guid.NewGuid(), OperationReference = "ALLOC-01"
        };
    }

    private static TransferFixtureData TransferFixture()
    {
        var sourceHub = ExistingHub();
        var destinationHub = ExistingHub();
        var sourceItem = NewInventoryItem(sourceHub.Id);
        return new TransferFixtureData
        {
            Request = new CreateInventoryTransferRequest
            {
                SourceInventoryItemId = sourceItem.Id, SourceReliefHubId = sourceHub.Id,
                DestinationReliefHubId = destinationHub.Id, Quantity = 5m
            },
            SourceItem = sourceItem, SourceHub = sourceHub, DestinationHub = destinationHub,
            ActorId = Guid.NewGuid()
        };
    }

    private static InventoryItem NewInventoryItem(Guid hubId) => new()
    {
        Id = Guid.NewGuid(), ReliefHubId = hubId, Name = "Rice", Category = DonationCategory.Food,
        UnitOfMeasurement = "kg", AvailableQuantity = 10m, ReservedQuantity = 2m,
        DistributedQuantity = 4m, UpdatedAtUtc = FixedUtc.AddHours(-1)
    };

    private static InventoryReceipt ExistingReceipt(ReceiptFixtureData fixture, string reference, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), ReliefHubId = fixture.Hub.Id, InventoryItemId = fixture.InventoryItem.Id,
        DonationId = fixture.Donation.Id, DonationItemId = fixture.DonationItem.Id,
        ReceivedQuantity = quantity, ReceiptOperationReference = reference,
        ReceivingActorUserId = Guid.NewGuid(), ReceivedAtUtc = FixedUtc.AddMinutes(-1)
    };

    private static object CreateVerifiedRequest(Guid requestId, bool isApproved) =>
        Activator.CreateInstance(
            VerifiedRequestType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: [requestId, isApproved],
            culture: null)
        ?? throw new InvalidOperationException("Could not create the trusted request verification record.");

    private static ReliefHub BuildHub(CreateReliefHubRequest request, DateTime utcNow) =>
        Invoke<ReliefHub>("BuildHub", [typeof(CreateReliefHubRequest), typeof(DateTime?)], request, utcNow);

    private static void ReplaceHub(ReliefHub hub, UpdateReliefHubRequest request, DateTime utcNow) =>
        Invoke("ReplaceHub", [typeof(ReliefHub), typeof(UpdateReliefHubRequest), typeof(DateTime?)], hub, request, utcNow);

    private static object PlanReceipt(ReceiptFixtureData fixture, DateTime utcNow) => Invoke(
        "PlanPhysicalReceipt",
        [typeof(CreateInventoryReceiptRequest), typeof(ReliefHub), typeof(InventoryItem), typeof(Donation),
            typeof(DonationItem), typeof(IEnumerable<InventoryReceipt>), typeof(Guid), typeof(DateTime?)],
        fixture.Request, fixture.Hub, fixture.InventoryItem, fixture.Donation, fixture.DonationItem,
        fixture.TrustedReceipts, fixture.ActorId, utcNow)
        ?? throw new InvalidOperationException("Receipt planning returned null.");

    private static object PlanAllocation(AllocationFixtureData fixture, DateTime utcNow) => Invoke(
        "PlanAllocation",
        [typeof(CreateInventoryAllocationRequest), typeof(InventoryItem), typeof(ReliefHub), VerifiedRequestType,
            typeof(Guid), typeof(string), typeof(DateTime?)],
        fixture.Request, fixture.InventoryItem, fixture.Hub, fixture.Verification,
        fixture.ActorId, fixture.OperationReference, utcNow)
        ?? throw new InvalidOperationException("Allocation planning returned null.");

    private static InventoryTransfer PlanTransfer(TransferFixtureData fixture, DateTime utcNow) => Invoke<InventoryTransfer>(
        "PlanTransfer",
        [typeof(CreateInventoryTransferRequest), typeof(InventoryItem), typeof(ReliefHub), typeof(ReliefHub), typeof(Guid), typeof(DateTime?)],
        fixture.Request, fixture.SourceItem, fixture.SourceHub, fixture.DestinationHub, fixture.ActorId, utcNow);

    private static object? Invoke(string methodName, Type[] parameterTypes, params object?[] arguments)
    {
        var method = typeof(InventoryService).GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types: parameterTypes,
            modifiers: null)
            ?? throw new MissingMethodException(typeof(InventoryService).FullName, methodName);
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static T Invoke<T>(string methodName, Type[] parameterTypes, params object?[] arguments) =>
        (T)(Invoke(methodName, parameterTypes, arguments)
            ?? throw new InvalidOperationException($"{methodName} returned null."));

    private static T GetProperty<T>(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        return (T)(property.GetValue(instance)
            ?? throw new InvalidOperationException($"{name} was null."));
    }

    private static (decimal Available, decimal Reserved, decimal Distributed, DateTime UpdatedAtUtc) Snapshot(InventoryItem item) =>
        (item.AvailableQuantity, item.ReservedQuantity, item.DistributedQuantity, item.UpdatedAtUtc);

    private static void SetBalance(InventoryItem item, string field, decimal value)
    {
        switch (field)
        {
            case "available": item.AvailableQuantity = value; break;
            case "reserved": item.ReservedQuantity = value; break;
            case "distributed": item.DistributedQuantity = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    private static void AssertTransaction(
        InventoryTransaction transaction, InventoryItem item, InventoryTransactionType type, decimal quantity,
        decimal availableBefore, decimal reservedBefore, decimal distributedBefore,
        decimal availableAfter, decimal reservedAfter, decimal distributedAfter,
        string operationReference, Guid actorId)
    {
        Assert.NotEqual(Guid.Empty, transaction.Id);
        Assert.Equal(item.Id, transaction.InventoryItemId);
        Assert.Equal(type, transaction.Type);
        Assert.Equal(quantity, transaction.Quantity);
        Assert.Equal(availableBefore, transaction.AvailableQuantityBefore);
        Assert.Equal(reservedBefore, transaction.ReservedQuantityBefore);
        Assert.Equal(distributedBefore, transaction.DistributedQuantityBefore);
        Assert.Equal(availableAfter, transaction.AvailableQuantityAfter);
        Assert.Equal(reservedAfter, transaction.ReservedQuantityAfter);
        Assert.Equal(distributedAfter, transaction.DistributedQuantityAfter);
        Assert.Equal(operationReference, transaction.RelatedOperationReference);
        Assert.Equal(actorId, transaction.ActorUserId);
        Assert.Equal(FixedUtc, transaction.TimestampUtc);
    }

    private sealed class ReceiptFixtureData
    {
        public required CreateInventoryReceiptRequest Request { get; set; }
        public required ReliefHub Hub { get; set; }
        public required InventoryItem InventoryItem { get; set; }
        public required Donation Donation { get; set; }
        public required DonationItem DonationItem { get; set; }
        public required List<InventoryReceipt> TrustedReceipts { get; set; }
        public required Guid ActorId { get; set; }
    }

    private sealed class AllocationFixtureData
    {
        public required CreateInventoryAllocationRequest Request { get; set; }
        public required InventoryItem InventoryItem { get; set; }
        public required ReliefHub Hub { get; set; }
        public required Guid ReliefRequestId { get; set; }
        public required object Verification { get; set; }
        public required Guid ActorId { get; set; }
        public required string OperationReference { get; set; }
    }

    private sealed class TransferFixtureData
    {
        public required CreateInventoryTransferRequest Request { get; set; }
        public required InventoryItem SourceItem { get; set; }
        public required ReliefHub SourceHub { get; set; }
        public required ReliefHub DestinationHub { get; set; }
        public required Guid ActorId { get; set; }
    }
}

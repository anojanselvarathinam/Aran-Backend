using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aran.Api.Modules.RescueLink.Donations;
using Xunit;

namespace Aran.UnitTests;

public sealed class DonationServiceTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 3, 8, 30, 0, DateTimeKind.Utc);

    [Fact]
    [Trait("TestCase", "D-01")]
    public void D01_BuildNewDonation_CreatesPendingAggregateWithInitialHistory()
    {
        // Arrange
        var request = ValidCreateRequest();
        var donorId = Guid.NewGuid();

        // Act
        var donation = Invoke<Donation>("BuildNewDonation", request, donorId, FixedUtc);

        // Assert
        Assert.NotEqual(Guid.Empty, donation.Id);
        Assert.Equal(donorId, donation.DonorUserId);
        Assert.Equal(DonationStatus.Pending, donation.Status);
        Assert.Equal(FixedUtc, donation.CreatedAtUtc);
        Assert.Equal(FixedUtc, donation.UpdatedAtUtc);
        var item = Assert.Single(donation.Items);
        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal(donation.Id, item.DonationId);
        Assert.Equal(request.Items![0].Name, item.Name);
        var history = Assert.Single(donation.StatusHistory);
        Assert.NotEqual(Guid.Empty, history.Id);
        Assert.Equal(donation.Id, history.DonationId);
        Assert.Null(history.PreviousStatus);
        Assert.Equal(DonationStatus.Pending, history.NewStatus);
        Assert.Equal(donorId, history.ActorUserId);
        Assert.Equal(FixedUtc, history.TimestampUtc);
    }

    [Fact]
    [Trait("TestCase", "D-02")]
    public void D02_BuildNewDonation_RejectsEmptyDonorId()
    {
        // Arrange
        var request = ValidCreateRequest();

        // Act / Assert
        Assert.Throws<ArgumentException>(() => Invoke("BuildNewDonation", request, Guid.Empty, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-03")]
    public void D03_BuildNewDonation_RejectsNullItemCollection()
    {
        // Arrange
        var request = ValidCreateRequest();
        request.Items = null;

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", request, Guid.NewGuid(), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-04")]
    public void D04_BuildNewDonation_RejectsEmptyItemCollection()
    {
        // Arrange
        var request = ValidCreateRequest();
        request.Items = [];

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", request, Guid.NewGuid(), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-05")]
    public void D05_BuildNewDonation_RejectsNullItemEntry()
    {
        // Arrange
        var request = ValidCreateRequest();
        request.Items = [null!];

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", request, Guid.NewGuid(), FixedUtc));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [Trait("TestCase", "D-06")]
    public void D06_BuildNewDonation_RejectsNonpositiveQuantity(decimal quantity)
    {
        // Arrange
        var request = ValidCreateRequest();
        request.Items![0].Quantity = quantity;

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", request, Guid.NewGuid(), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-07")]
    public void D07_DonationHelpers_RejectUndefinedEnumsAndInvalidReviewStatus()
    {
        // Arrange
        var invalidDelivery = ValidCreateRequest();
        invalidDelivery.DeliveryMethod = (DonationDeliveryMethod)999;
        var invalidCategory = ValidCreateRequest();
        invalidCategory.Items![0].Category = (DonationCategory)999;
        var donation = PendingDonation(Guid.NewGuid());
        var invalidReview = new ReviewDonationRequest { Status = DonationStatus.Pending };

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", invalidDelivery, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", invalidCategory, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingReview", donation, invalidReview, Guid.NewGuid(), FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-08")]
    public void D08_BuildNewDonation_RejectsIncompleteAndOutOfRangeCoordinates()
    {
        // Arrange
        var latitudeOnly = ValidCreateRequest();
        latitudeOnly.CollectionLatitude = 6.9m;
        var longitudeOnly = ValidCreateRequest();
        longitudeOnly.CollectionLongitude = 79.8m;
        var latitudeOutOfRange = ValidCreateRequest();
        latitudeOutOfRange.CollectionLatitude = 90.01m;
        latitudeOutOfRange.CollectionLongitude = 79.8m;
        var longitudeOutOfRange = ValidCreateRequest();
        longitudeOutOfRange.CollectionLatitude = 6.9m;
        longitudeOutOfRange.CollectionLongitude = 180.01m;
        var updateDonation = PendingDonation(Guid.NewGuid());
        var incompleteUpdate = new UpdateDonationRequest { CollectionLatitude = 6.9m };

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", latitudeOnly, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", longitudeOnly, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", latitudeOutOfRange, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("BuildNewDonation", longitudeOutOfRange, Guid.NewGuid(), FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingUpdate", updateDonation, incompleteUpdate, updateDonation.DonorUserId, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "D-09")]
    public void D09_ApplyPendingUpdate_AppliesAuthorizedDonorEdits()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        var request = new UpdateDonationRequest
        {
            DonorName = "Updated Donor",
            DonorPhone = "+94770000002",
            DonorEmail = "updated@example.test",
            CollectionAddress = "Updated collection address",
            DeliveryMethod = DonationDeliveryMethod.VolunteerCollection
        };

        // Act
        Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc);

        // Assert
        Assert.Equal("Updated Donor", donation.DonorName);
        Assert.Equal("+94770000002", donation.DonorPhone);
        Assert.Equal("updated@example.test", donation.DonorEmail);
        Assert.Equal("Updated collection address", donation.CollectionAddress);
        Assert.Equal(DonationDeliveryMethod.VolunteerCollection, donation.DeliveryMethod);
        Assert.Equal(DonationStatus.Pending, donation.Status);
        Assert.Equal(FixedUtc, donation.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "D-10")]
    public void D10_ApplyPendingUpdate_RejectsUnauthorizedDonorWithoutMutation()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var donation = PendingDonation(ownerId);
        var originalName = donation.DonorName;
        var originalEmail = donation.DonorEmail;
        var originalAddress = donation.CollectionAddress;
        var originalUpdatedAt = donation.UpdatedAtUtc;
        var originalItems = donation.Items;
        var originalHistoryCount = donation.StatusHistory.Count;
        var request = new UpdateDonationRequest { DonorName = "Must not be applied" };

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Invoke("ApplyPendingUpdate", donation, request, Guid.NewGuid(), FixedUtc));
        Assert.Equal(originalName, donation.DonorName);
        Assert.Equal(originalEmail, donation.DonorEmail);
        Assert.Equal(originalAddress, donation.CollectionAddress);
        Assert.Equal(originalUpdatedAt, donation.UpdatedAtUtc);
        Assert.Same(originalItems, donation.Items);
        Assert.Equal(originalHistoryCount, donation.StatusHistory.Count);
    }

    [Fact]
    [Trait("TestCase", "D-11")]
    public void D11_ApplyPendingUpdate_RejectsNonPendingDonationWithoutMutation()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        donation.Status = DonationStatus.Accepted;
        var originalName = donation.DonorName;
        var originalUpdatedAt = donation.UpdatedAtUtc;
        var request = new UpdateDonationRequest { DonorName = "Must not be applied" };

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc));
        Assert.Equal(DonationStatus.Accepted, donation.Status);
        Assert.Equal(originalName, donation.DonorName);
        Assert.Equal(originalUpdatedAt, donation.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "D-12")]
    public void D12_ApplyPendingUpdate_WithdrawsPendingDonationAndRecordsHistory()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        var request = new UpdateDonationRequest { Withdraw = true };

        // Act
        Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc);

        // Assert
        Assert.Equal(DonationStatus.Withdrawn, donation.Status);
        Assert.Equal(FixedUtc, donation.UpdatedAtUtc);
        var history = Assert.Single(donation.StatusHistory);
        Assert.Equal(DonationStatus.Pending, history.PreviousStatus);
        Assert.Equal(DonationStatus.Withdrawn, history.NewStatus);
        Assert.Equal(donorId, history.ActorUserId);
        Assert.Null(history.Reason);
        Assert.Equal(FixedUtc, history.TimestampUtc);
    }

    [Fact]
    [Trait("TestCase", "D-13")]
    public void D13_ApplyPendingUpdate_ClearEmailRemovesExistingEmail()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        donation.DonorEmail = "private@example.test";
        var request = new UpdateDonationRequest { ClearEmail = true };

        // Act
        Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc);

        // Assert
        Assert.Null(donation.DonorEmail);
        Assert.Equal(FixedUtc, donation.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "D-14")]
    public void D14_ApplyPendingUpdate_RejectsClearEmailWithSuppliedEmailWithoutMutation()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        var originalEmail = donation.DonorEmail;
        var originalUpdatedAt = donation.UpdatedAtUtc;
        var request = new UpdateDonationRequest { ClearEmail = true, DonorEmail = "new@example.test" };

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc));
        Assert.Equal(originalEmail, donation.DonorEmail);
        Assert.Equal(originalUpdatedAt, donation.UpdatedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "D-15")]
    public void D15_ApplyPendingUpdate_AddressChangeWithoutCoordinatesClearsStoredPair()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        donation.CollectionLatitude = 6.9m;
        donation.CollectionLongitude = 79.8m;
        var request = new UpdateDonationRequest { CollectionAddress = "New address" };

        // Act
        Invoke("ApplyPendingUpdate", donation, request, donorId, FixedUtc);

        // Assert
        Assert.Equal("New address", donation.CollectionAddress);
        Assert.Null(donation.CollectionLatitude);
        Assert.Null(donation.CollectionLongitude);
    }

    [Fact]
    [Trait("TestCase", "D-16")]
    public void D16_ApplyPendingUpdate_RejectsEmptyUpdateAndWithdrawalWithEdits()
    {
        // Arrange
        var emptyUpdateDonation = PendingDonation(Guid.NewGuid());
        var withdrawalDonation = PendingDonation(Guid.NewGuid());
        var emptyUpdate = new UpdateDonationRequest();
        var conflictingWithdrawal = new UpdateDonationRequest { Withdraw = true, DonorName = "Conflicting edit" };
        var originalName = withdrawalDonation.DonorName;
        var originalStatus = withdrawalDonation.Status;
        var originalHistoryCount = withdrawalDonation.StatusHistory.Count;

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingUpdate", emptyUpdateDonation, emptyUpdate, emptyUpdateDonation.DonorUserId, FixedUtc));
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingUpdate", withdrawalDonation, conflictingWithdrawal, withdrawalDonation.DonorUserId, FixedUtc));
        Assert.Equal(originalName, withdrawalDonation.DonorName);
        Assert.Equal(originalStatus, withdrawalDonation.Status);
        Assert.Equal(originalHistoryCount, withdrawalDonation.StatusHistory.Count);
    }

    [Fact]
    [Trait("TestCase", "D-17")]
    public void D17_ApplyPendingReview_AcceptsDonationAndRecordsHistory()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var donation = PendingDonation(Guid.NewGuid());
        var request = new ReviewDonationRequest { Status = DonationStatus.Accepted };

        // Act
        Invoke("ApplyPendingReview", donation, request, adminId, FixedUtc);

        // Assert
        Assert.Equal(DonationStatus.Accepted, donation.Status);
        Assert.Null(donation.ReviewReason);
        Assert.Equal(FixedUtc, donation.UpdatedAtUtc);
        var history = Assert.Single(donation.StatusHistory);
        Assert.Equal(DonationStatus.Pending, history.PreviousStatus);
        Assert.Equal(DonationStatus.Accepted, history.NewStatus);
        Assert.Equal(adminId, history.ActorUserId);
        Assert.Null(history.Reason);
        Assert.Equal(FixedUtc, history.TimestampUtc);
    }

    [Fact]
    [Trait("TestCase", "D-18")]
    public void D18_ApplyPendingReview_RejectionTrimsAndStoresReason()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var donation = PendingDonation(Guid.NewGuid());
        var request = new ReviewDonationRequest { Status = DonationStatus.Rejected, Reason = "  Items are unsuitable  " };

        // Act
        Invoke("ApplyPendingReview", donation, request, adminId, FixedUtc);

        // Assert
        Assert.Equal(DonationStatus.Rejected, donation.Status);
        Assert.Equal("Items are unsuitable", donation.ReviewReason);
        var history = Assert.Single(donation.StatusHistory);
        Assert.Equal(DonationStatus.Rejected, history.NewStatus);
        Assert.Equal(adminId, history.ActorUserId);
        Assert.Equal("Items are unsuitable", history.Reason);
        Assert.Equal(FixedUtc, history.TimestampUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("TestCase", "D-19")]
    public void D19_ApplyPendingReview_RejectsMissingOrBlankRejectionReason(string? reason)
    {
        // Arrange
        var donation = PendingDonation(Guid.NewGuid());
        var originalStatus = donation.Status;
        var originalUpdatedAt = donation.UpdatedAtUtc;
        var request = new ReviewDonationRequest { Status = DonationStatus.Rejected, Reason = reason };

        // Act / Assert
        Assert.Throws<ValidationException>(() => Invoke("ApplyPendingReview", donation, request, Guid.NewGuid(), FixedUtc));
        Assert.Equal(originalStatus, donation.Status);
        Assert.Equal(originalUpdatedAt, donation.UpdatedAtUtc);
        Assert.Empty(donation.StatusHistory);
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [Trait("TestCase", "D-20")]
    public void D20_ApplyPendingUpdate_RejectsNonUtcTimestampBeforeMutation(DateTimeKind kind)
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        var originalName = donation.DonorName;
        var originalUpdatedAt = donation.UpdatedAtUtc;
        var originalEmail = donation.DonorEmail;
        var request = new UpdateDonationRequest { DonorName = "Must not be applied" };
        var invalidTimestamp = DateTime.SpecifyKind(FixedUtc, kind);

        // Act / Assert
        Assert.Throws<ArgumentException>(() => Invoke("ApplyPendingUpdate", donation, request, donorId, invalidTimestamp));
        Assert.Equal(originalName, donation.DonorName);
        Assert.Equal(originalEmail, donation.DonorEmail);
        Assert.Equal(originalUpdatedAt, donation.UpdatedAtUtc);
        Assert.Empty(donation.StatusHistory);
    }

    [Fact]
    [Trait("TestCase", "D-21")]
    public void D21_ApplyPendingHelpers_PreserveExplicitUtcTimestamps()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var updateDonation = PendingDonation(donorId);
        var updateTime = FixedUtc.AddMinutes(5);
        var adminDonation = PendingDonation(Guid.NewGuid());
        var reviewTime = FixedUtc.AddMinutes(10);

        // Act
        Invoke("ApplyPendingUpdate", updateDonation, new UpdateDonationRequest { DonorName = "UTC Update" }, donorId, updateTime);
        Invoke("ApplyPendingReview", adminDonation, new ReviewDonationRequest { Status = DonationStatus.Accepted }, Guid.NewGuid(), reviewTime);

        // Assert
        Assert.Equal(updateTime, updateDonation.UpdatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, updateDonation.UpdatedAtUtc.Kind);
        Assert.Equal(reviewTime, adminDonation.UpdatedAtUtc);
        var history = Assert.Single(adminDonation.StatusHistory);
        Assert.Equal(reviewTime, history.TimestampUtc);
        Assert.Equal(DateTimeKind.Utc, history.TimestampUtc.Kind);
    }

    [Fact]
    [Trait("TestCase", "D-22")]
    public void D22_ToResponse_ExcludesPrivateFieldsAndInternalIdentities()
    {
        // Arrange
        var donorId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var donation = PendingDonation(donorId);
        donation.DonorName = "PRIVATE_DONOR_NAME";
        donation.DonorPhone = "PRIVATE_PHONE_94770000000";
        donation.DonorEmail = "private-contact@example.test";
        donation.CollectionAddress = "PRIVATE_COLLECTION_ADDRESS";
        donation.CollectionLatitude = 6.9123m;
        donation.CollectionLongitude = 79.8123m;
        donation.ReviewReason = "PRIVATE_ENTITY_REVIEW_REASON";
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(),
            DonationId = donation.Id,
            PreviousStatus = DonationStatus.Pending,
            NewStatus = DonationStatus.Rejected,
            ActorUserId = actorId,
            Reason = "PRIVATE_HISTORY_REASON",
            TimestampUtc = FixedUtc
        });

        // Act
        var response = Invoke<DonationResponse>("ToResponse", donation);
        var json = JsonSerializer.Serialize(response);

        // Assert
        Assert.DoesNotContain("PRIVATE_DONOR_NAME", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_PHONE_94770000000", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private-contact@example.test", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_COLLECTION_ADDRESS", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_ENTITY_REVIEW_REASON", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_HISTORY_REASON", json, StringComparison.Ordinal);
        Assert.DoesNotContain(actorId.ToString(), json, StringComparison.Ordinal);
        Assert.Null(Assert.Single(response.StatusHistory).Reason);
        var responsePropertyNames = typeof(DonationResponse).GetProperties().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("DonorUserId", responsePropertyNames);
        Assert.DoesNotContain("DonorName", responsePropertyNames);
        Assert.DoesNotContain("DonorPhone", responsePropertyNames);
        Assert.DoesNotContain("DonorEmail", responsePropertyNames);
        Assert.DoesNotContain("CollectionAddress", responsePropertyNames);
        Assert.DoesNotContain("CollectionLatitude", responsePropertyNames);
        Assert.DoesNotContain("CollectionLongitude", responsePropertyNames);
        Assert.DoesNotContain("ReviewReason", responsePropertyNames);
        Assert.DoesNotContain("ActorUserId", typeof(DonationStatusHistoryResponse).GetProperties().Select(property => property.Name));
    }

    private static CreateDonationRequest ValidCreateRequest() => new()
    {
        DonorName = "Synthetic Donor",
        DonorPhone = "+94770000001",
        DonorEmail = "donor@example.test",
        CollectionAddress = "Synthetic Collection Address",
        DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
        Items =
        [
            new DonationItemRequest
            {
                Category = DonationCategory.Food,
                Name = "Rice",
                Quantity = 2.5m,
                UnitOfMeasurement = "kg",
                Description = "Synthetic donation item"
            }
        ]
    };

    private static Donation PendingDonation(Guid donorId)
    {
        var donationId = Guid.NewGuid();
        return new Donation
        {
            Id = donationId,
            DonorUserId = donorId,
            DonorName = "Original Donor",
            DonorPhone = "+94770000001",
            DonorEmail = "original@example.test",
            CollectionAddress = "Original Address",
            CollectionLatitude = 6.9m,
            CollectionLongitude = 79.8m,
            DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
            Status = DonationStatus.Pending,
            CreatedAtUtc = FixedUtc.AddHours(-1),
            UpdatedAtUtc = FixedUtc.AddHours(-1),
            Items = new List<DonationItem>
            {
                new DonationItem
                {
                    Id = Guid.NewGuid(),
                    DonationId = donationId,
                    Category = DonationCategory.Food,
                    Name = "Rice",
                    Quantity = 2.5m,
                    UnitOfMeasurement = "kg",
                    Description = "Existing item"
                }
            },
            StatusHistory = []
        };
    }

    private static object? Invoke(string methodName, params object?[] arguments)
    {
        var method = typeof(DonationService).GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(DonationService).FullName, methodName);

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

    private static T Invoke<T>(string methodName, params object?[] arguments) =>
        (T)(Invoke(methodName, arguments) ?? throw new InvalidOperationException($"{methodName} returned null."));
}

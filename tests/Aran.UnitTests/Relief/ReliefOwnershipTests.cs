using Aran.Api.Modules.RescueLink.Relief;

namespace Aran.UnitTests.Relief;

public class ReliefOwnershipTests
{
    private readonly ReliefRequestService _service = new();

    private static ReliefRequest Request(string owner, ReliefRequestStatus status) => new()
    {
        OwnerId = owner,
        AffectedPersonCount = 2,
        Urgency = ReliefUrgency.Normal,
        LocationDescription = "Town",
        Status = status
    };

    private static ReliefRequestCorrectionDto Correction() => new()
    {
        AffectedPersonCount = 3,
        Urgency = ReliefUrgency.High,
        LocationDescription = "Updated town",
        Latitude = 6.9,
        Longitude = 79.8,
        Items = [new ReliefItemDto("Clothing", "Shirts", "pcs", 5)]
    };

    [Fact]
    public void ApplyCorrection_AllowsOwnerOnlyWhileSubmittedOrUnderReview()
    {
        var entity = Request("owner-1", ReliefRequestStatus.Submitted);
        Assert.Null(_service.ApplyCorrection(entity, Correction(), "owner-1", null, DateTimeOffset.UtcNow));
        Assert.Equal(3, entity.AffectedPersonCount);
        Assert.Equal(ReliefUrgency.High, entity.Urgency);
    }

    [Fact]
    public void ApplyCorrection_RejectsCrossUserAndFinalStatuses()
    {
        var entity = Request("owner-1", ReliefRequestStatus.Submitted);
        Assert.Equal("forbidden", _service.ApplyCorrection(entity, Correction(), "other-user", null, DateTimeOffset.UtcNow));

        entity.Status = ReliefRequestStatus.Approved;
        Assert.Equal("conflict", _service.ApplyCorrection(entity, Correction(), "owner-1", null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ApplyCorrection_UsesGuestOwnerWithoutCrossingOwnershipBoundary()
    {
        var guestId = Guid.NewGuid();
        var entity = new ReliefRequest
        {
            OwnerGuestId = guestId,
            AffectedPersonCount = 2,
            Urgency = ReliefUrgency.Normal,
            LocationDescription = "Town",
            Status = ReliefRequestStatus.Submitted
        };

        Assert.Null(_service.ApplyCorrection(entity, Correction(), null, guestId, DateTimeOffset.UtcNow));
        Assert.Equal(3, entity.AffectedPersonCount);
        Assert.Equal(
            "forbidden",
            _service.ApplyCorrection(entity, Correction(), null, Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Equal(
            "forbidden",
            _service.ApplyCorrection(entity, Correction(), "registered-user", null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void UserResponse_NeverIncludesAdminNotes()
    {
        var entity = Request("owner-1", ReliefRequestStatus.UnderReview);
        entity.AdminNotes = "SECRET review";
        entity.StatusHistory.Add(new ReliefRequestStatusHistory
        {
            PreviousStatus = ReliefRequestStatus.Submitted,
            NewStatus = ReliefRequestStatus.UnderReview,
            ChangedBy = "admin-9",
            Note = "internal"
        });

        var dto = ReliefResponseMapper.ToUserDto(entity);
        var json = System.Text.Json.JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("SECRET", json);
        Assert.DoesNotContain("admin-9", json);
        Assert.DoesNotContain("AdminNotes", json, StringComparison.OrdinalIgnoreCase);
    }
}

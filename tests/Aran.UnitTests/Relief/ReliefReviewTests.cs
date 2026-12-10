using Aran.Api.Modules.RescueLink.Relief;

namespace Aran.UnitTests.Relief;

public class ReliefReviewTests
{
    private readonly ReliefWorkflowService _workflow = new();

    [Theory]
    [InlineData(ReliefRequestStatus.Submitted, true)]
    [InlineData(ReliefRequestStatus.UnderReview, true)]
    [InlineData(ReliefRequestStatus.Approved, false)]
    [InlineData(ReliefRequestStatus.Rejected, false)]
    [InlineData(ReliefRequestStatus.Fulfilled, false)]
    public void CanReview_OnlyBeforeFinalDecision(ReliefRequestStatus status, bool expected)
    {
        Assert.Equal(expected, _workflow.CanReview(status));
    }

    [Fact]
    public void CreateHistory_CapturesActorNoteAndStatuses()
    {
        var id = Guid.NewGuid();
        var h = _workflow.CreateHistory(id, ReliefRequestStatus.Submitted, ReliefRequestStatus.UnderReview, "admin-1", "Review started");
        Assert.Equal(id, h.ReliefRequestId);
        Assert.Equal(ReliefRequestStatus.Submitted, h.PreviousStatus);
        Assert.Equal(ReliefRequestStatus.UnderReview, h.NewStatus);
        Assert.Equal("admin-1", h.ChangedBy);
        Assert.Equal("Review started", h.Note);
    }

    [Fact]
    public void AdminDto_ExposesReviewNotes_UserDtoDoesNot()
    {
        var e = new ReliefRequest
        {
            OwnerId = "u1",
            AffectedPersonCount = 1,
            LocationDescription = "x",
            AdminNotes = "Call coordinator",
            Status = ReliefRequestStatus.UnderReview
        };
        Assert.Equal("Call coordinator", ReliefResponseMapper.ToAdminDto(e).AdminNotes);
        Assert.DoesNotContain("Call coordinator", System.Text.Json.JsonSerializer.Serialize(ReliefResponseMapper.ToUserDto(e)));
    }
}

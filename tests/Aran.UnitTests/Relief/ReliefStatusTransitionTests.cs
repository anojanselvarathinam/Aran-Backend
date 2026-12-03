using Aran.Api.Modules.RescueLink.Relief;

namespace Aran.UnitTests.Relief;

public class ReliefStatusTransitionTests
{
    private readonly ReliefWorkflowService _workflow = new();

    [Theory]
    [InlineData(ReliefRequestStatus.Submitted, ReliefRequestStatus.UnderReview, true)]
    [InlineData(ReliefRequestStatus.Submitted, ReliefRequestStatus.Cancelled, true)]
    [InlineData(ReliefRequestStatus.Submitted, ReliefRequestStatus.Approved, false)]
    [InlineData(ReliefRequestStatus.UnderReview, ReliefRequestStatus.Approved, true)]
    [InlineData(ReliefRequestStatus.UnderReview, ReliefRequestStatus.Rejected, true)]
    [InlineData(ReliefRequestStatus.UnderReview, ReliefRequestStatus.Fulfilled, false)]
    [InlineData(ReliefRequestStatus.Approved, ReliefRequestStatus.PartiallyFulfilled, true)]
    [InlineData(ReliefRequestStatus.Approved, ReliefRequestStatus.Fulfilled, true)]
    [InlineData(ReliefRequestStatus.PartiallyFulfilled, ReliefRequestStatus.Fulfilled, true)]
    [InlineData(ReliefRequestStatus.Fulfilled, ReliefRequestStatus.Approved, false)]
    [InlineData(ReliefRequestStatus.Rejected, ReliefRequestStatus.UnderReview, false)]
    public void CanTransition_EnforcesPermittedEdges(ReliefRequestStatus from, ReliefRequestStatus to, bool expected)
    {
        Assert.Equal(expected, _workflow.CanTransition(from, to));
    }

    [Fact]
    public void FulfillmentMarkers_AreDistinctFromApproval_AndDoNotProveDelivery()
    {
        Assert.False(_workflow.IsFulfillmentMarker(ReliefRequestStatus.Approved));
        Assert.True(_workflow.IsFulfillmentMarker(ReliefRequestStatus.PartiallyFulfilled));
        Assert.True(_workflow.IsFulfillmentMarker(ReliefRequestStatus.Fulfilled));
    }
}

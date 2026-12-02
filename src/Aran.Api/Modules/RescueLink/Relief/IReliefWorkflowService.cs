namespace Aran.Api.Modules.RescueLink.Relief;

public interface IReliefWorkflowService
{
    bool CanTransition(ReliefRequestStatus current, ReliefRequestStatus next);
    ReliefRequestStatusHistory CreateHistory(Guid requestId, ReliefRequestStatus? previous, ReliefRequestStatus next, string actor, string? note);
}

public sealed class ReliefWorkflowService : IReliefWorkflowService
{
    public bool CanTransition(ReliefRequestStatus current, ReliefRequestStatus next) => current switch
    {
        ReliefRequestStatus.Submitted => next is ReliefRequestStatus.UnderReview or ReliefRequestStatus.Cancelled,
        ReliefRequestStatus.UnderReview => next is ReliefRequestStatus.Approved or ReliefRequestStatus.Rejected or ReliefRequestStatus.Cancelled,
        ReliefRequestStatus.Approved => next is ReliefRequestStatus.PartiallyFulfilled or ReliefRequestStatus.Fulfilled,
        ReliefRequestStatus.PartiallyFulfilled => next is ReliefRequestStatus.Fulfilled,
        _ => false
    };

    public ReliefRequestStatusHistory CreateHistory(Guid requestId, ReliefRequestStatus? previous, ReliefRequestStatus next, string actor, string? note) => new()
    {
        ReliefRequestId = requestId, PreviousStatus = previous, NewStatus = next, ChangedBy = actor, Note = note, ChangedAt = DateTimeOffset.UtcNow
    };
}

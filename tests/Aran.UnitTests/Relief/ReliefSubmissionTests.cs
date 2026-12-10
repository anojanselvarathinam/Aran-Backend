using Aran.Api.Modules.RescueLink.Relief;

namespace Aran.UnitTests.Relief;

public class ReliefSubmissionTests
{
    private readonly ReliefRequestService _service = new();

    private static ReliefRequestCreateDto ValidDto() => new()
    {
        AffectedPersonCount = 4,
        Urgency = ReliefUrgency.High,
        LocationDescription = "Colombo",
        Latitude = 6.9271,
        Longitude = 79.8612,
        Items =
        [
            new ReliefItemDto("Water", "Drinking water", "litre", 20),
            new ReliefItemDto("Food", "Rice", "kg", 10)
        ]
    };

    [Fact]
    public void ValidateSubmission_AcceptsSupportedCategoriesAndCoordinatePair()
    {
        Assert.Null(_service.ValidateSubmission(ValidDto()));
    }

    [Fact]
    public void ValidateSubmission_RejectsPartialCoordinates_AndUnknownCategory()
    {
        var badCoords = new ReliefRequestCreateDto
        {
            AffectedPersonCount = 2,
            Urgency = ReliefUrgency.Normal,
            LocationDescription = "Town",
            Latitude = 6.9,
            Longitude = null,
            Items = [new ReliefItemDto("Water", "Water", "litre", 1)]
        };
        Assert.Contains("coordinate pair", _service.ValidateSubmission(badCoords));

        var badCategory = new ReliefRequestCreateDto
        {
            AffectedPersonCount = 2,
            Urgency = ReliefUrgency.Normal,
            LocationDescription = "Town",
            Items = [new ReliefItemDto("GoldBars", "Bars", "unit", 1)]
        };
        Assert.Contains("Unsupported relief category", _service.ValidateSubmission(badCategory));
    }

    [Fact]
    public void CreateRequest_SeedsOwnerSubmittedHistoryAndItems()
    {
        var now = DateTimeOffset.Parse("2026-03-01T00:00:00Z");
        var e = _service.CreateRequest(ValidDto(), "user-42", null, now);

        Assert.Equal("user-42", e.OwnerId);
        Assert.Equal(ReliefRequestStatus.Submitted, e.Status);
        Assert.Equal(2, e.Items.Count);
        Assert.Single(e.StatusHistory);
        Assert.Equal(ReliefRequestStatus.Submitted, e.StatusHistory.First().NewStatus);
        Assert.Equal("user-42", e.StatusHistory.First().ChangedBy);
        Assert.Null(e.AdminNotes);
    }
}

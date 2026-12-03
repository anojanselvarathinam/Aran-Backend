using System.Text.Json;
using Aran.Api.Modules.RescueLink.Relief;

namespace Aran.UnitTests.Relief;

public class ReliefSerializationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReferenceHandler = null
    };

    private static ReliefRequest SampleRequest()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var request = new ReliefRequest
        {
            Id = id,
            OwnerId = "user-1",
            AffectedPersonCount = 4,
            Urgency = ReliefUrgency.High,
            LocationDescription = "Colombo",
            Latitude = 6.9271,
            Longitude = 79.8612,
            Status = ReliefRequestStatus.UnderReview,
            AdminNotes = "INTERNAL: contact coordinator",
            CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
            UpdatedAt = DateTimeOffset.Parse("2026-01-02T00:00:00Z")
        };

        var item = new ReliefRequestItem
        {
            Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            ReliefRequestId = id,
            Category = "Water",
            ItemName = "Drinking water",
            Unit = "litre",
            Quantity = 20,
            ReliefRequest = request
        };
        request.Items.Add(item);

        var history = new ReliefRequestStatusHistory
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            ReliefRequestId = id,
            PreviousStatus = ReliefRequestStatus.Submitted,
            NewStatus = ReliefRequestStatus.UnderReview,
            ChangedBy = "admin-actor",
            Note = "Review started",
            ChangedAt = DateTimeOffset.Parse("2026-01-02T00:00:00Z"),
            ReliefRequest = request
        };
        request.StatusHistory.Add(history);
        return request;
    }

    [Fact]
    public void UserDto_SerializesWithoutCycles_AndOmitsSensitiveFields()
    {
        var dto = ReliefResponseMapper.ToUserDto(SampleRequest());
        var json = JsonSerializer.Serialize(dto, JsonOptions);

        Assert.Contains("\"status\":1", json);
        Assert.Contains("\"urgency\":2", json);
        Assert.DoesNotContain("adminNotes", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INTERNAL", json);
        Assert.DoesNotContain("admin-actor", json);
        Assert.DoesNotContain("Review started", json);
        Assert.DoesNotContain("reliefRequest", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AdminDto_IncludesNotes_ButHasNoNavigationCycles()
    {
        var dto = ReliefResponseMapper.ToAdminDto(SampleRequest());
        var json = JsonSerializer.Serialize(dto, JsonOptions);

        Assert.Contains("INTERNAL: contact coordinator", json);
        Assert.Contains("admin-actor", json);
        Assert.Contains("Review started", json);
        Assert.DoesNotContain("\"reliefRequest\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"items\":", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"statusHistory\":", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EntityGraph_WouldRequireReferenceHandling_WhileDtoDoesNot()
    {
        var entity = SampleRequest();
        Assert.ThrowsAny<JsonException>(() =>
            JsonSerializer.Serialize(entity, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                MaxDepth = 32
            }));

        var dtoJson = JsonSerializer.Serialize(ReliefResponseMapper.ToUserDto(entity), JsonOptions);
        Assert.Contains("drinking water", dtoJson, StringComparison.OrdinalIgnoreCase);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public class RescueLinkPostgresApiTests : IClassFixture<RescueLinkPostgresWebApplicationFactory>, IAsyncLifetime
{
    private readonly RescueLinkPostgresWebApplicationFactory _factory;
    private readonly List<Guid> _disasterIds = [];
    private readonly List<Guid> _shelterIds = [];
    private readonly List<Guid> _reliefIds = [];
    private static readonly Guid AdminId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");
    private static readonly Guid AdminSessionId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb2");

    public RescueLinkPostgresApiTests(RescueLinkPostgresWebApplicationFactory factory) => _factory = factory;

    private string Token(Guid subject, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>();
        Guid? session = roles.Any(r => r.Equals("admin", StringComparison.OrdinalIgnoreCase)) ? AdminSessionId : null;
        if (session is not null)
            _factory.EnsureAdminPrincipal(subject, session.Value);
        return jwt.CreateAccessToken(subject, roles, session);
    }

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Postgres_DisasterShelterRelief_PersistAndEnforceRules()
    {
        var admin = Client(Token(AdminId, "admin"));
        var user = Client(Token(Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc3")));
        var other = Client(Token(Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc4")));

        var createDisaster = await admin.PostAsJsonAsync("/api/rescuelink/admin/disasters", new
        {
            titleEnglish = "PG Flood",
            titleSinhala = "s",
            titleTamil = "t",
            contentEnglish = "Move",
            contentSinhala = "c",
            contentTamil = "c",
            category = "Flood",
            sourceAttribution = "DMC"
        });
        Assert.Equal(HttpStatusCode.Created, createDisaster.StatusCode);
        var disasterId = (await createDisaster.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        _disasterIds.Add(disasterId);

        Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync($"/api/rescuelink/disasters/{disasterId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/rescuelink/admin/disasters/{disasterId}/status",
            new { verificationStatus = 1, publicationStatus = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync($"/api/rescuelink/disasters/{disasterId}")).StatusCode);

        var createShelter = await admin.PostAsJsonAsync("/api/rescuelink/admin/shelters", new
        {
            name = "PG Hall",
            address = "Town",
            latitude = 6.9271,
            longitude = 79.8612,
            contactName = "Duty",
            contactPhone = "+94112223333",
            capacity = 50,
            availablePlaces = 20,
            facilities = new[] { "Water" },
            sourceAttribution = "Local",
            isVerified = true
        });
        Assert.Equal(HttpStatusCode.Created, createShelter.StatusCode);
        var shelterId = (await createShelter.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        _shelterIds.Add(shelterId);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/rescuelink/admin/shelters/{shelterId}/evacuation-guidance", new
        {
            contentEnglish = "Assemble",
            contentSinhala = "s",
            contentTamil = "t",
            sourceAttribution = "Local",
            isVerified = true
        })).StatusCode);

        var guidance = await Client().GetAsync("/api/rescuelink/evacuation-guidance");
        var guidanceJson = await guidance.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, guidance.StatusCode);
        Assert.Contains("does not guarantee", guidanceJson);
        Assert.DoesNotContain("+94112223333", guidanceJson);

        var createRelief = await user.PostAsJsonAsync("/api/rescuelink/relief-requests", new
        {
            affectedPersonCount = 2,
            urgency = 2,
            locationDescription = "Colombo PG",
            latitude = 6.9,
            longitude = 79.8,
            items = new[] { new { category = "Water", itemName = "Drinking water", unit = "litre", quantity = 7 } }
        });
        Assert.Equal(HttpStatusCode.Created, createRelief.StatusCode);
        var reliefJson = await createRelief.Content.ReadAsStringAsync();
        Assert.DoesNotContain("adminNotes", reliefJson, StringComparison.OrdinalIgnoreCase);
        var reliefId = (await createRelief.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        _reliefIds.Add(reliefId);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/rescuelink/relief-requests/{reliefId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync($"/api/rescuelink/relief-requests/{reliefId}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await user.PatchAsJsonAsync($"/api/rescuelink/relief-requests/{reliefId}", new
        {
            affectedPersonCount = 3,
            urgency = 2,
            locationDescription = "Colombo PG corrected",
            latitude = 6.9,
            longitude = 79.8,
            items = new[] { new { category = "Food", itemName = "Rice", unit = "kg", quantity = 4 } }
        })).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync(
            $"/api/rescuelink/admin/relief-requests/{reliefId}/status",
            new { status = 2, note = "skip" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(
            $"/api/rescuelink/admin/relief-requests/{reliefId}/review",
            new { adminNotes = "SECRET-PG" })).StatusCode);
        var ownerAfterReview = await user.GetAsync($"/api/rescuelink/relief-requests/{reliefId}");
        var ownerBody = await ownerAfterReview.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SECRET-PG", ownerBody);
        Assert.DoesNotContain("adminNotes", ownerBody, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(
            $"/api/rescuelink/admin/relief-requests/{reliefId}/status",
            new { status = 2, note = "Approved" })).StatusCode);

        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/sos")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/donations-deliveries")).StatusCode);

        var report = await admin.GetAsync("/api/rescuelink/admin/reports/relief");
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        Assert.Contains("requestedQuantity", await report.Content.ReadAsStringAsync());
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.ReliefRequests.RemoveRange(db.ReliefRequests.Where(x => _reliefIds.Contains(x.Id)));
        db.EvacuationGuidance.RemoveRange(db.EvacuationGuidance.Where(x => _shelterIds.Contains(x.ShelterId)));
        db.Shelters.RemoveRange(db.Shelters.Where(x => _shelterIds.Contains(x.Id)));
        db.Disasters.RemoveRange(db.Disasters.Where(x => _disasterIds.Contains(x.Id)));
        await db.SaveChangesAsync();
    }

    public Task InitializeAsync() => Task.CompletedTask;
}

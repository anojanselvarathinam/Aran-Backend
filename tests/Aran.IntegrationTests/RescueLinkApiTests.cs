using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public class RescueLinkApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private readonly RescueLinkWebApplicationFactory _factory;
    private readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };

    public RescueLinkApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    private string Token(string subject, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        return jwt.CreateAccessToken(subject, roles);
    }

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task PublicDisasters_ReturnsEmptyOk()
    {
        var response = await Client().GetAsync("/api/rescuelink/disasters");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AdminDisaster_CreatePublishAndPublicRead()
    {
        var admin = Client(Token("admin-1", "Admin"));
        var create = await admin.PostAsJsonAsync("/api/rescuelink/admin/disasters", new
        {
            titleEnglish = "Flood alert",
            titleSinhala = "ගංවතුර",
            titleTamil = "வெள்ளம்",
            contentEnglish = "Move higher.",
            contentSinhala = "ඉහළට",
            contentTamil = "மேலே",
            category = "Flood",
            sourceAttribution = "DMC"
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = createdDoc.RootElement.GetProperty("id").GetGuid();

        var publicBefore = await Client().GetAsync($"/api/rescuelink/disasters/{id}");
        Assert.Equal(HttpStatusCode.NotFound, publicBefore.StatusCode);

        var status = await admin.PatchAsJsonAsync($"/api/rescuelink/admin/disasters/{id}/status", new
        {
            verificationStatus = 1,
            publicationStatus = 2
        });
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);

        var publicAfter = await Client().GetAsync($"/api/rescuelink/disasters/{id}");
        Assert.Equal(HttpStatusCode.OK, publicAfter.StatusCode);
    }

    [Fact]
    public async Task Relief_OwnershipPrivacyAndAdminForbidden()
    {
        var userClient = Client(Token("user-1"));
        var otherClient = Client(Token("user-2"));
        var adminClient = Client(Token("admin-1", "Admin"));

        var create = await userClient.PostAsJsonAsync("/api/rescuelink/relief-requests", new
        {
            affectedPersonCount = 2,
            urgency = 2,
            locationDescription = "Town",
            latitude = 6.9,
            longitude = 79.8,
            items = new[] { new { category = "Water", itemName = "Drinking water", unit = "litre", quantity = 10 } }
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = created.RootElement.GetProperty("id").GetGuid();
        Assert.False(created.RootElement.TryGetProperty("adminNotes", out _));

        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.GetAsync($"/api/rescuelink/relief-requests/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await userClient.GetAsync($"/api/rescuelink/relief-requests/{id}")).StatusCode);

        var review = await adminClient.PatchAsJsonAsync($"/api/rescuelink/admin/relief-requests/{id}/review", new { adminNotes = "SECRET" });
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);

        var ownerView = await userClient.GetAsync($"/api/rescuelink/relief-requests/{id}");
        var ownerJson = await ownerView.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SECRET", ownerJson);
        Assert.DoesNotContain("adminNotes", ownerJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AdminRoutes_RejectMissingAndNonAdminTokens()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(Token("user-9")).GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);
    }

    [Fact]
    public async Task Reports_SosAndDonations_Return501()
    {
        var admin = Client(Token("admin-1", "Admin"));
        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/sos")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/donations-deliveries")).StatusCode);
    }

    [Fact]
    public async Task ShelterAndGuidance_VerifiedOnly()
    {
        var admin = Client(Token("admin-1", "Admin"));
        var create = await admin.PostAsJsonAsync("/api/rescuelink/admin/shelters", new
        {
            name = "Hall",
            address = "Town",
            latitude = 6.9271,
            longitude = 79.8612,
            contactName = "Duty",
            contactPhone = "+94112223333",
            capacity = 100,
            availablePlaces = 40,
            facilities = new[] { "Water" },
            sourceAttribution = "Local authority",
            isVerified = true
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("id").GetGuid();

        var guidance = await admin.PutAsJsonAsync($"/api/rescuelink/admin/shelters/{id}/evacuation-guidance", new
        {
            contentEnglish = "Assemble",
            contentSinhala = "රැස්",
            contentTamil = "கூடு",
            sourceAttribution = "Local authority",
            isVerified = true
        });
        Assert.Equal(HttpStatusCode.OK, guidance.StatusCode);

        var list = await Client().GetAsync("/api/rescuelink/evacuation-guidance");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var json = await list.Content.ReadAsStringAsync();
        Assert.Contains("does not guarantee", json);
        Assert.DoesNotContain("+94112223333", json);
    }

    [Fact]
    public async Task ReliefStatus_RejectsInvalidTransition()
    {
        var user = Client(Token("user-status"));
        var admin = Client(Token("admin-1", "Admin"));
        var create = await user.PostAsJsonAsync("/api/rescuelink/relief-requests", new
        {
            affectedPersonCount = 1,
            urgency = 1,
            locationDescription = "Town",
            items = new[] { new { category = "Food", itemName = "Rice", unit = "kg", quantity = 5 } }
        });
        using var doc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("id").GetGuid();

        var bad = await admin.PatchAsJsonAsync($"/api/rescuelink/admin/relief-requests/{id}/status", new { status = 2, note = "skip" });
        Assert.Equal(HttpStatusCode.Conflict, bad.StatusCode);
    }
}

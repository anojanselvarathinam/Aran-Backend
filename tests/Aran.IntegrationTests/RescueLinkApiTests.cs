using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Providers;
using Microsoft.Extensions.DependencyInjection;
using Aran.Api.Infrastructure.Persistence;
using DisasterEntity = Aran.Api.Modules.RescueLink.DisasterInformation.Models.DisasterInformation;
using DisasterVerification = Aran.Api.Modules.RescueLink.DisasterInformation.Models.VerificationStatus;
using DisasterPublication = Aran.Api.Modules.RescueLink.DisasterInformation.Models.PublicationStatus;
using ShelterEntity = Aran.Api.Modules.RescueLink.Shelters.Shelter;
using GuidanceEntity = Aran.Api.Modules.RescueLink.Shelters.EvacuationGuidance;

namespace Aran.IntegrationTests;

public class RescueLinkApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private readonly RescueLinkWebApplicationFactory _factory;
    private readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };
    private static readonly Guid AdminId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
    private static readonly Guid AdminSessionId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb1");

    public RescueLinkApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    private string Token(Guid subject, params string[] roles)
    {
        var roleCodes = roles.Length == 0 ? ["normal_user"] : roles;
        if (roleCodes.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase)))
        {
            _factory.EnsureAdminPrincipal(subject, AdminSessionId);
            return IssueToken(subject, roleCodes, adminSessionId: AdminSessionId);
        }

        var mobileSessionId = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(subject, mobileSessionId, roleCodes);
        return IssueToken(subject, roleCodes, mobileSessionId: mobileSessionId);
    }

    private string IssueToken(Guid subject, IEnumerable<string> roles, Guid? adminSessionId = null,
        Guid? mobileSessionId = null, TimeSpan? lifetime = null)
    {
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>();
        return jwt.CreateAccessToken(subject, roles, adminSessionId, lifetime, mobileSessionId);
    }

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task SosOpenApiListsAllOperationsAndBothAllowedAuthenticationSchemes()
    {
        using var client = Client();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        var expected = new[]
        {
            ("post", "/api/rescuelink/sos"),
            ("get", "/api/rescuelink/sos"),
            ("get", "/api/rescuelink/sos/{id}"),
            ("get", "/api/rescuelink/sos/{id}/history"),
            ("patch", "/api/rescuelink/sos/{id}/communication-status"),
            ("get", "/api/rescuelink/emergency-contacts"),
            ("post", "/api/rescuelink/emergency-contacts"),
            ("put", "/api/rescuelink/emergency-contacts/{id}"),
            ("delete", "/api/rescuelink/emergency-contacts/{id}"),
            ("get", "/api/admin/sos"),
            ("get", "/api/admin/sos/{id}"),
            ("patch", "/api/admin/sos/{id}/review"),
            ("patch", "/api/admin/sos/{id}/location")
        };

        foreach (var (method, route) in expected)
            Assert.True(paths.GetProperty(route).TryGetProperty(method, out _), $"Missing OpenAPI operation {method} {route}.");

        var sosSecurity = paths.GetProperty("/api/rescuelink/sos").GetProperty("post")
            .GetProperty("security").EnumerateArray()
            .SelectMany(requirement => requirement.EnumerateObject().Select(scheme => scheme.Name))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Bearer", sosSecurity);
        Assert.Contains("Guest", sosSecurity);

        var adminSecurity = paths.GetProperty("/api/admin/sos").GetProperty("get")
            .GetProperty("security").EnumerateArray()
            .SelectMany(requirement => requirement.EnumerateObject().Select(scheme => scheme.Name))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Bearer", adminSecurity);
        Assert.DoesNotContain("Guest", adminSecurity);
    }

    [Fact]
    public async Task PublicDisasters_ReturnsEmptyOk()
    {
        var response = await Client().GetAsync("/api/rescuelink/disasters");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SosSubmissionContactsOwnershipAndAdminAuthorization()
    {
        var userId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var owner = Client(Token(userId));
        var other = Client(Token(otherId));
        var noCredentials = await Client().PostAsJsonAsync("/api/rescuelink/sos", new { clientRequestId = Guid.NewGuid(), isForSelf = true });
        Assert.Equal(HttpStatusCode.Unauthorized, noCredentials.StatusCode);

        foreach (var role in new[] { "normal_user", "service_provider", "donor", "volunteer" })
        {
            var roleUserId = Guid.NewGuid();
            var token = Token(roleUserId, role);
            if (role == "service_provider")
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Aran.Api.Infrastructure.Persistence.AranDbContext>();
                db.Providers.Add(new Provider { ProviderId = Guid.NewGuid(), UserId = roleUserId, DisplayName = "Verified SOS provider", VerificationStatus = ProviderVerificationStatus.Verified, IsActive = true });
                db.SaveChanges();
            }
            var roleClient = Client(token);
            var response = await roleClient.PostAsJsonAsync("/api/rescuelink/sos", new { clientRequestId = Guid.NewGuid(), isForSelf = true, description = "Assistance requested" });
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"role={role}, status={response.StatusCode}, body={await response.Content.ReadAsStringAsync()}");
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Received", json.GetProperty("serverReceiptStatus").GetString());
            Assert.Equal("NotConfigured", json.GetProperty("demonstrationReceiverStatus").GetString());
            Assert.Equal("location unavailable", json.GetProperty("compactSmsPayload").GetString()!.Split(';')[1].Trim());
        }

        var contact = await owner.PostAsJsonAsync("/api/rescuelink/emergency-contacts", new { name = "Trusted contact", phoneNumber = "712345678", relationship = "Family", notifyOnSos = true });
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        var contactJson = await contact.Content.ReadFromJsonAsync<JsonElement>();
        var contactId = contactJson.GetProperty("id").GetGuid();
        Assert.Equal("+94712345678", contactJson.GetProperty("phoneNumber").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/rescuelink/emergency-contacts", new { name = "Duplicate", phoneNumber = "0712345678", notifyOnSos = true })).StatusCode);

        var requestId = Guid.NewGuid();
        var submitted = await owner.PostAsJsonAsync("/api/rescuelink/sos", new { clientRequestId = requestId, isForSelf = false, affectedPersonName = "Synthetic person", selectedEmergencyContactIds = new[] { contactId }, latitude = 6.9, longitude = 79.8 });
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submittedJson = await submitted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(submittedJson.GetProperty("personalSmsRecipients").EnumerateArray());
        var id = submittedJson.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/rescuelink/sos/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/rescuelink/emergency-contacts/{contactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/rescuelink/sos", new { clientRequestId = requestId, isForSelf = false, affectedPersonName = "Different person", selectedEmergencyContactIds = new[] { contactId }, latitude = 6.9, longitude = 79.8 })).StatusCode);

        var adminRoute = await owner.GetAsync("/api/admin/sos");
        Assert.Equal(HttpStatusCode.Forbidden, adminRoute.StatusCode);
        var admin = Client(Token(AdminId, "admin"));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/sos?page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/admin/sos/{id}/review", new { status = "UnderReview", note = "Human review" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/admin/sos/{id}/location", new { latitude = 6.91, longitude = 79.81, reason = "Confirmed during call" })).StatusCode);
        var privateDetail = await owner.GetAsync($"/api/rescuelink/sos/{id}");
        Assert.Equal(HttpStatusCode.OK, privateDetail.StatusCode);
        var privateJson = await privateDetail.Content.ReadAsStringAsync();
        Assert.Contains("+94712345678", privateJson);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/admin/sos/{id}")).StatusCode);
    }

    [Fact]
    public async Task AdminDisaster_CreatePublishAndPublicRead()
    {
        var admin = Client(Token(AdminId, "admin"));
        var create = await admin.PostAsJsonAsync("/api/rescuelink/admin/disasters", new
        {
            titleEnglish = "Flood alert",
            titleSinhala = "s",
            titleTamil = "t",
            contentEnglish = "Move higher.",
            contentSinhala = "c",
            contentTamil = "c",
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
        var userId = Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc1");
        var otherId = Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc2");
        var userClient = Client(Token(userId));
        var otherClient = Client(Token(otherId));
        var adminClient = Client(Token(AdminId, "admin"));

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
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(Token(Guid.Parse("dddddddd-dddd-dddd-dddd-ddddddddddd9"))).GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);
    }

    [Fact]
    public async Task MobileAuthentication_RejectsMissingUnknownExpiredAndRevokedSessions()
    {
        var userId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeee9");
        var roleCodes = new[] { "normal_user" };
        var activeSession = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(userId, activeSession, roleCodes);

        var missingSession = Client(IssueToken(userId, roleCodes));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await missingSession.GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);

        var unknownSession = Client(IssueToken(userId, roleCodes, mobileSessionId: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await unknownSession.GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);

        var expiredSessionId = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(userId, expiredSessionId, roleCodes,
            expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));
        var expiredSession = Client(IssueToken(userId, roleCodes, mobileSessionId: expiredSessionId));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await expiredSession.GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);

        var revokedSessionId = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(userId, revokedSessionId, roleCodes,
            revokedAtUtc: DateTime.UtcNow);
        var revokedSession = Client(IssueToken(userId, roleCodes, mobileSessionId: revokedSessionId));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await revokedSession.GetAsync("/api/rescuelink/admin/dashboard/summary")).StatusCode);
    }

    [Fact]
    public async Task Reports_SosAndDonations_Return501()
    {
        var admin = Client(Token(AdminId, "admin"));
        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/sos")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await admin.GetAsync("/api/rescuelink/admin/reports/donations-deliveries")).StatusCode);
    }

    [Fact]
    public async Task ShelterAndGuidance_VerifiedOnly()
    {
        var admin = Client(Token(AdminId, "admin"));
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
            contentSinhala = "s",
            contentTamil = "t",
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
        var user = Client(Token(Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeee1")));
        var admin = Client(Token(AdminId, "admin"));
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

    [Fact]
    public async Task RemainingRoutes_UpdateCorrectionMineAdminListDashboardPreparedness()
    {
        var admin = Client(Token(AdminId, "admin"));
        var user = Client(Token(Guid.Parse("ffffffff-ffff-ffff-ffff-fffffffffff1")));

        var createDisaster = await admin.PostAsJsonAsync("/api/rescuelink/admin/disasters", new
        {
            titleEnglish = "Coverage",
            titleSinhala = "s",
            titleTamil = "t",
            contentEnglish = "Body",
            contentSinhala = "c",
            contentTamil = "c",
            category = "Flood",
            sourceAttribution = "DMC"
        });
        Assert.Equal(HttpStatusCode.Created, createDisaster.StatusCode);
        var disasterId = (await createDisaster.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var updateDisaster = await admin.PutAsJsonAsync($"/api/rescuelink/admin/disasters/{disasterId}", new
        {
            titleEnglish = "Coverage updated",
            titleSinhala = "s",
            titleTamil = "t",
            contentEnglish = "Body 2",
            contentSinhala = "c",
            contentTamil = "c",
            category = "Flood",
            sourceAttribution = "DMC"
        });
        Assert.Equal(HttpStatusCode.OK, updateDisaster.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync("/api/rescuelink/preparedness")).StatusCode);

        var createShelter = await admin.PostAsJsonAsync("/api/rescuelink/admin/shelters", new
        {
            name = "Coverage Hall",
            address = "Town",
            latitude = 6.9,
            longitude = 79.8,
            contactName = "Duty",
            contactPhone = "+94110000000",
            capacity = 80,
            availablePlaces = 30,
            facilities = new[] { "Water" },
            sourceAttribution = "Local",
            isVerified = true
        });
        Assert.Equal(HttpStatusCode.Created, createShelter.StatusCode);
        var shelterId = (await createShelter.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var updateShelter = await admin.PutAsJsonAsync($"/api/rescuelink/admin/shelters/{shelterId}", new
        {
            name = "Coverage Hall 2",
            address = "Town",
            latitude = 6.9,
            longitude = 79.8,
            contactName = "Duty",
            contactPhone = "+94110000000",
            capacity = 80,
            availablePlaces = 25,
            facilities = new[] { "Water", "Food" },
            sourceAttribution = "Local",
            isVerified = true
        });
        Assert.Equal(HttpStatusCode.OK, updateShelter.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync("/api/rescuelink/shelters")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync($"/api/rescuelink/shelters/{shelterId}")).StatusCode);

        var createRelief = await user.PostAsJsonAsync("/api/rescuelink/relief-requests", new
        {
            affectedPersonCount = 3,
            urgency = 1,
            locationDescription = "Coverage town",
            items = new[] { new { category = "Food", itemName = "Rice", unit = "kg", quantity = 4 } }
        });
        Assert.Equal(HttpStatusCode.Created, createRelief.StatusCode);
        var reliefId = (await createRelief.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var correct = await user.PatchAsJsonAsync($"/api/rescuelink/relief-requests/{reliefId}", new
        {
            affectedPersonCount = 4,
            urgency = 2,
            locationDescription = "Coverage town corrected",
            items = new[] { new { category = "Water", itemName = "Bottles", unit = "litre", quantity = 12 } }
        });
        Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync("/api/rescuelink/relief-requests/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/rescuelink/admin/relief-requests")).StatusCode);

        var dashboard = await admin.GetAsync("/api/rescuelink/admin/dashboard/summary");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        var dashBody = await dashboard.Content.ReadAsStringAsync();
        using var dashDoc = JsonDocument.Parse(dashBody);
        Assert.True(dashDoc.RootElement.TryGetProperty("sos", out var sos));
        Assert.Equal(JsonValueKind.Object, sos.ValueKind);
        Assert.True(sos.TryGetProperty("total", out _));
        Assert.True(sos.TryGetProperty("byReviewStatus", out _));
        Assert.Contains("unavailableDatasets", dashBody);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/rescuelink/admin/reports/relief")).StatusCode);
    }

    [Fact]
    public async Task AdminDisasterRead_RequiresAdmin()
    {
        var id = Guid.NewGuid();
        var user = Client(Token(Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeee7")));
        foreach (var route in new[] { "/api/rescuelink/admin/disasters", $"/api/rescuelink/admin/disasters/{id}" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(route)).StatusCode);
        }
    }

    [Fact]
    public async Task AdminDisasterRead_ReturnsEveryStateWhilePublicStaysRestricted()
    {
        var category = $"AdminRead-{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        var draft = SeedDisaster(category, DisasterVerification.Pending, DisasterPublication.Draft, null, null);
        var expired = SeedDisaster(category, DisasterVerification.Verified, DisasterPublication.Published, now.AddDays(-2), now.AddHours(-1));
        var archived = SeedDisaster(category, DisasterVerification.Rejected, DisasterPublication.Archived, null, null);
        var active = SeedDisaster(category, DisasterVerification.Verified, DisasterPublication.Published, now.AddHours(-1), now.AddDays(1));
        SeedDisaster($"Other-{Guid.NewGuid():N}", DisasterVerification.Verified, DisasterPublication.Published, now, null);

        var admin = Client(Token(AdminId, "admin"));
        var listResponse = await admin.GetAsync($"/api/rescuelink/admin/disasters?category={category}");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listDoc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        var rows = listDoc.RootElement.EnumerateArray().ToList();
        Assert.Equal(
            new[] { draft, expired, archived, active }.OrderBy(x => x),
            rows.Select(r => r.GetProperty("id").GetGuid()).OrderBy(x => x));
        Assert.All(rows, r =>
        {
            Assert.Equal(category, r.GetProperty("category").GetString());
            Assert.Equal(JsonValueKind.Number, r.GetProperty("verificationStatus").ValueKind);
            Assert.Equal(JsonValueKind.Number, r.GetProperty("publicationStatus").ValueKind);
        });

        var unfiltered = await admin.GetAsync("/api/rescuelink/admin/disasters");
        using var unfilteredDoc = JsonDocument.Parse(await unfiltered.Content.ReadAsStringAsync());
        Assert.Contains(unfilteredDoc.RootElement.EnumerateArray(), r => r.GetProperty("id").GetGuid() == draft);

        var draftDetail = await admin.GetAsync($"/api/rescuelink/admin/disasters/{draft}");
        Assert.Equal(HttpStatusCode.OK, draftDetail.StatusCode);
        using (var doc = JsonDocument.Parse(await draftDetail.Content.ReadAsStringAsync()))
        {
            Assert.Equal((int)DisasterVerification.Pending, doc.RootElement.GetProperty("verificationStatus").GetInt32());
            Assert.Equal((int)DisasterPublication.Draft, doc.RootElement.GetProperty("publicationStatus").GetInt32());
        }

        var expiredDetail = await admin.GetAsync($"/api/rescuelink/admin/disasters/{expired}");
        Assert.Equal(HttpStatusCode.OK, expiredDetail.StatusCode);
        using (var doc = JsonDocument.Parse(await expiredDetail.Content.ReadAsStringAsync()))
            Assert.True(doc.RootElement.GetProperty("expiresAt").GetDateTimeOffset() < DateTimeOffset.UtcNow);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/rescuelink/admin/disasters/{Guid.NewGuid()}")).StatusCode);

        // Public visibility is unchanged: only verified, published, unexpired records.
        var publicList = await Client().GetAsync($"/api/rescuelink/disasters?category={category}");
        using var publicDoc = JsonDocument.Parse(await publicList.Content.ReadAsStringAsync());
        Assert.Equal(new[] { active }, publicDoc.RootElement.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        foreach (var hidden in new[] { draft, expired, archived })
            Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync($"/api/rescuelink/disasters/{hidden}")).StatusCode);
    }

    private Guid SeedDisaster(string category, DisasterVerification verification, DisasterPublication publication,
        DateTimeOffset? publishedAt, DateTimeOffset? expiresAt)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var entity = new DisasterEntity
        {
            TitleEnglish = "Seeded", TitleSinhala = "s", TitleTamil = "t",
            ContentEnglish = "c", ContentSinhala = "c", ContentTamil = "c",
            Category = category, SourceAttribution = "Test source",
            VerificationStatus = verification, PublicationStatus = publication,
            PublishedAt = publishedAt, ExpiresAt = expiresAt,
        };
        db.Disasters.Add(entity);
        db.SaveChanges();
        return entity.Id;
    }

    [Fact]
    public async Task AdminShelterRead_RequiresAdmin()
    {
        var id = Guid.NewGuid();
        var user = Client(Token(Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeee8")));
        foreach (var route in new[] { "/api/rescuelink/admin/shelters", $"/api/rescuelink/admin/shelters/{id}" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(route)).StatusCode);
        }
    }

    [Fact]
    public async Task AdminShelterRead_ReturnsEveryShelterWhilePublicStaysRestricted()
    {
        var prefix = $"AdminRead-{Guid.NewGuid():N}";
        var verifiedOpen = SeedShelter($"{prefix}-A verified open", isVerified: true, capacity: 100, available: 40);
        var verifiedFull = SeedShelter($"{prefix}-B verified full", isVerified: true, capacity: 50, available: 0);
        var unverifiedOpen = SeedShelter($"{prefix}-C unverified open", isVerified: false, capacity: 80, available: 80, withUnverifiedGuidance: true);
        var unverifiedFull = SeedShelter($"{prefix}-D unverified full", isVerified: false, capacity: 30, available: 0);

        var admin = Client(Token(AdminId, "admin"));
        var listResponse = await admin.GetAsync("/api/rescuelink/admin/shelters");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listDoc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        var all = listDoc.RootElement.EnumerateArray().ToList();
        var mine = all.Where(r => r.GetProperty("name").GetString()!.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        // Seeded names share a prefix and differ by A-D, so this also checks the name order.
        Assert.Equal(new[] { verifiedOpen, verifiedFull, unverifiedOpen, unverifiedFull }, mine.Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(new[] { true, true, false, false }, mine.Select(r => r.GetProperty("isVerified").GetBoolean()));
        Assert.Equal(new[] { 40, 0, 80, 0 }, mine.Select(r => r.GetProperty("availablePlaces").GetInt32()));
        var guidance = mine[2].GetProperty("evacuationGuidance");
        Assert.Equal(JsonValueKind.Object, guidance.ValueKind);
        Assert.False(guidance.GetProperty("isVerified").GetBoolean());

        foreach (var id in new[] { unverifiedFull, verifiedFull })
        {
            var detail = await admin.GetAsync($"/api/rescuelink/admin/shelters/{id}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var doc = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(id, doc.RootElement.GetProperty("id").GetGuid());
            Assert.Equal(0, doc.RootElement.GetProperty("availablePlaces").GetInt32());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/rescuelink/admin/shelters/{Guid.NewGuid()}")).StatusCode);

        // Public visibility is unchanged: the list shows only verified shelters with places; detail only verified ones.
        var publicList = await Client().GetAsync("/api/rescuelink/shelters");
        using var publicDoc = JsonDocument.Parse(await publicList.Content.ReadAsStringAsync());
        var publicIds = publicDoc.RootElement.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Contains(verifiedOpen, publicIds);
        Assert.DoesNotContain(verifiedFull, publicIds);
        Assert.DoesNotContain(unverifiedOpen, publicIds);
        Assert.DoesNotContain(unverifiedFull, publicIds);
        Assert.False(publicDoc.RootElement.EnumerateArray().First().TryGetProperty("isVerified", out _));
        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync($"/api/rescuelink/shelters/{verifiedFull}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync($"/api/rescuelink/shelters/{unverifiedOpen}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync($"/api/rescuelink/shelters/{unverifiedFull}")).StatusCode);
    }

    private Guid SeedShelter(string name, bool isVerified, int capacity, int available, bool withUnverifiedGuidance = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var shelter = new ShelterEntity
        {
            Name = name, Address = "Test address", Latitude = 7, Longitude = 80,
            Capacity = capacity, AvailablePlaces = available, SourceAttribution = "Test source", IsVerified = isVerified,
        };
        db.Shelters.Add(shelter);
        if (withUnverifiedGuidance)
        {
            db.EvacuationGuidance.Add(new GuidanceEntity
            {
                ShelterId = shelter.Id, ContentEnglish = "Go north", ContentSinhala = "s", ContentTamil = "t",
                SourceAttribution = "Test source", IsVerified = false,
            });
        }
        db.SaveChanges();
        return shelter.Id;
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

/// <summary>HTTP authorization, caching and privacy for the read-only admin volunteer monitoring endpoints.</summary>
public class AdminVolunteerApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private static readonly Guid AdminId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaab01");
    private static readonly Guid AdminSessionId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbb01");
    private readonly RescueLinkWebApplicationFactory _factory;

    public AdminVolunteerApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    public static TheoryData<string> Routes => new()
    {
        "/api/rescuelink/admin/volunteers",
        "/api/rescuelink/admin/volunteer-tasks",
        $"/api/rescuelink/admin/volunteer-tasks/{Guid.NewGuid()}"
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Routes_RequireAnAdministrator(string route)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync(route)).StatusCode);
        foreach (var role in new[] { "normal_user", "donor", "volunteer" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(Token(Guid.NewGuid(), role)).GetAsync(route)).StatusCode);
    }

    [Fact]
    public async Task Admin_ReadsVolunteersAndTasks_WithNoStoreAndWithoutPrivateDetails()
    {
        var (applicant, taskId) = Seed();
        var admin = Client(Token(AdminId, "admin"));

        using var volunteers = await admin.GetAsync("/api/rescuelink/admin/volunteers?applicationStatus=Pending&page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, volunteers.StatusCode);
        Assert.True(volunteers.Headers.CacheControl?.NoStore);
        var volunteersJson = await volunteers.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(volunteersJson))
        {
            var row = doc.RootElement.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("userId").GetGuid() == applicant);
            Assert.Equal("Pending", row.GetProperty("applicationStatus").GetString());
            Assert.Equal("Integration Volunteer", row.GetProperty("displayName").GetString());
            Assert.Equal("Galle", row.GetProperty("applicantDeclared").GetProperty("district").GetString());
            Assert.Equal("Evenings", row.GetProperty("applicantDeclared").GetProperty("availability").GetString());
            Assert.False(row.TryGetProperty("reason", out _));
            Assert.Equal(100, doc.RootElement.GetProperty("pageSize").GetInt32());
            Assert.True(doc.RootElement.GetProperty("totalCount").GetInt64() >= 1);
            Assert.True(doc.RootElement.GetProperty("distinctVolunteerCount").GetInt64() >= 1);
        }
        foreach (var secret in new[] { "+94775550000", "199912345678", "Private Lane" })
            Assert.DoesNotContain(secret, volunteersJson);

        using var tasks = await admin.GetAsync("/api/rescuelink/admin/volunteer-tasks?stage=Open");
        Assert.Equal(HttpStatusCode.OK, tasks.StatusCode);
        Assert.True(tasks.Headers.CacheControl?.NoStore);
        using (var doc = JsonDocument.Parse(await tasks.Content.ReadAsStringAsync()))
        {
            var row = doc.RootElement.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("taskId").GetGuid() == taskId);
            Assert.Equal("Open", row.GetProperty("stage").GetString());
            Assert.True(row.GetProperty("isOpen").GetBoolean());
            Assert.Equal("NotConfirmed", row.GetProperty("receiverConfirmation").GetString());
        }

        using var detail = await admin.GetAsync($"/api/rescuelink/admin/volunteer-tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.True(detail.Headers.CacheControl?.NoStore);
        var detailJson = await detail.Content.ReadAsStringAsync();
        foreach (var secret in new[] { "Private Lane", "+94775550001", "Donor Example", "6.0535", "80.2210" })
            Assert.DoesNotContain(secret, detailJson);
    }

    [Fact]
    public async Task Admin_GetsNotFoundAndValidationProblems()
    {
        var admin = Client(Token(AdminId, "admin"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/rescuelink/admin/volunteer-tasks/{Guid.NewGuid()}")).StatusCode);
        foreach (var route in new[]
        {
            "/api/rescuelink/admin/volunteers?applicationStatus=Unknown",
            "/api/rescuelink/admin/volunteers?pageSize=101",
            "/api/rescuelink/admin/volunteers?page=0",
            "/api/rescuelink/admin/volunteer-tasks?stage=Assigned",
            "/api/rescuelink/admin/volunteer-tasks?pageSize=0"
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(route)).StatusCode);
    }

    // Fictional records in the factory's isolated in-memory database.
    private (Guid Applicant, Guid TaskId) Seed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var role = db.Roles.SingleOrDefault(x => x.RoleCode == "volunteer" && x.Scope == "rescuelink");
        if (role is null)
        {
            role = new Role { RoleId = Guid.NewGuid(), RoleCode = "volunteer", Scope = "rescuelink" };
            db.Roles.Add(role);
        }
        var applicant = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.Users.Add(new User { UserId = applicant, LoginIdentifier = $"{applicant:N}@private.test",
            NormalizedLoginIdentifier = $"{applicant:N}@PRIVATE.TEST", AccountStatus = "active",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        db.UserProfiles.Add(new UserProfile { UserId = applicant, DisplayName = "Integration Volunteer",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        db.RoleApplications.Add(new RoleApplication
        {
            ApplicationId = Guid.NewGuid(), UserId = applicant, RoleId = role.RoleId, Status = RoleApplicationStatus.Pending,
            Reason = "Volunteer registration\nPhone: +94775550000\nDistrict: Galle\nAddress: 3 Private Lane, Galle\nAvailability: Evenings\nID: NIC 199912345678",
            CreatedAt = now, UpdatedAt = now
        });

        var needId = Guid.NewGuid();
        db.ReliefRequests.Add(new ReliefRequest
        {
            Id = needId, OwnerId = Guid.NewGuid().ToString("D"), AffectedPersonCount = 2, Urgency = ReliefUrgency.Normal,
            LocationDescription = "Private Lane, Galle", Latitude = 6.0535, Longitude = 80.2210, Status = ReliefRequestStatus.Approved
        });
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = Guid.NewGuid(), DonorName = "Donor Example", DonorPhone = "+94775550001",
            CollectionAddress = "4 Private Lane, Galle", CollectionLatitude = 6.0535m, CollectionLongitude = 80.2210m,
            DeliveryMethod = DonationDeliveryMethod.VolunteerCollection, ReliefRequestId = needId,
            Status = DonationStatus.Pending, CreatedAtUtc = now, UpdatedAtUtc = now
        };
        db.Donations.Add(donation);
        var taskId = Guid.NewGuid();
        db.ReliefDeliveries.Add(new ReliefDelivery
        {
            Id = taskId, RouteType = DeliveryRouteType.DonorToRecipient, DonationId = donation.Id, ReliefRequestId = needId,
            Status = DeliveryStatus.PendingAssignment, CreatedByActorUserId = donation.DonorUserId, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        db.SaveChanges();
        return (applicant, taskId);
    }

    private string Token(Guid subject, params string[] roles)
    {
        if (roles.Contains("admin"))
        {
            _factory.EnsureAdminPrincipal(subject, AdminSessionId);
            return IssueToken(subject, roles, adminSessionId: AdminSessionId);
        }
        var mobileSessionId = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(subject, mobileSessionId, roles);
        return IssueToken(subject, roles, mobileSessionId: mobileSessionId);
    }

    private string IssueToken(Guid subject, IEnumerable<string> roles, Guid? adminSessionId = null, Guid? mobileSessionId = null)
    {
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>();
        return jwt.CreateAccessToken(subject, roles, adminSessionId, null, mobileSessionId);
    }

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

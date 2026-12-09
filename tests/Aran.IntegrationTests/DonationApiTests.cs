using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public sealed class DonationApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private readonly RescueLinkWebApplicationFactory _factory;
    private static readonly Guid AdminId = Guid.NewGuid();

    public DonationApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task DonationRoutes_RequireAuthenticationAndCorrectRoles()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().PostAsJsonAsync("/api/rescuelink/donations", ValidCreate())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().GetAsync("/api/rescuelink/donations/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().GetAsync("/api/rescuelink/admin/donations")).StatusCode);

        var ordinary = Client(Token(Guid.NewGuid(), "normal_user"));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await ordinary.PostAsJsonAsync("/api/rescuelink/donations", ValidCreate())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await ordinary.GetAsync("/api/rescuelink/admin/donations")).StatusCode);
    }

    [Fact]
    public async Task DonationEndpoints_CreateMineGetAndUpdate_EnforceOwnershipAndPrivacy()
    {
        var donorId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var donor = Client(Token(donorId, "donor"));
        var other = Client(Token(otherId, "donor"));

        var create = await donor.PostAsJsonAsync("/api/rescuelink/donations", ValidCreate());
        Assert.True(create.StatusCode == HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        var body = await create.Content.ReadAsStringAsync();
        Assert.DoesNotContain("+94771234567", body);
        Assert.DoesNotContain("Private collection address", body);
        using var document = JsonDocument.Parse(body);
        var id = document.RootElement.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await donor.GetAsync("/api/rescuelink/donations/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await donor.GetAsync($"/api/rescuelink/donations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/rescuelink/donations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PatchAsJsonAsync(
            $"/api/rescuelink/donations/{id}", new { donorName = "Unauthorized edit" })).StatusCode);

        var update = await donor.PatchAsJsonAsync($"/api/rescuelink/donations/{id}", new { clearEmail = true });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await donor.GetAsync($"/api/rescuelink/donations/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task DonationCreateAndUpdate_RejectInvalidInputWithBadRequest()
    {
        var donor = Client(Token(Guid.NewGuid(), "donor"));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await donor.PostAsJsonAsync("/api/rescuelink/donations", new { donorName = "Invalid" })).StatusCode);

        var created = await donor.PostAsJsonAsync("/api/rescuelink/donations", ValidCreate());
        using var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = document.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/donations/{id}", new { })).StatusCode);
    }

    [Fact]
    public async Task AdminDonationEndpoints_ListAndReview_RejectInvalidTransitions()
    {
        var donor = Client(Token(Guid.NewGuid(), "donor"));
        var admin = Client(Token(AdminId, "admin"));
        var create = await donor.PostAsJsonAsync("/api/rescuelink/donations", ValidCreate());
        using var document = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = document.RootElement.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK,
            (await admin.GetAsync("/api/rescuelink/admin/donations?status=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.GetAsync("/api/rescuelink/admin/donations?status=999")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.GetAsync("/api/rescuelink/admin/donations")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PatchAsJsonAsync($"/api/rescuelink/admin/donations/{id}/review",
                new { status = 2, reason = " " })).StatusCode);

        var accepted = await admin.PatchAsJsonAsync($"/api/rescuelink/admin/donations/{id}/review", new { status = 1 });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PatchAsJsonAsync($"/api/rescuelink/admin/donations/{id}/review", new { status = 2, reason = "Too late" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PatchAsJsonAsync($"/api/rescuelink/admin/donations/{Guid.NewGuid()}/review", new { status = 1 })).StatusCode);
    }

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private string Token(Guid subject, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        var issuer = scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>();
        var isAdmin = roles.Any(r => r.Equals("admin", StringComparison.OrdinalIgnoreCase));
        if (isAdmin)
        {
            var sid = Guid.NewGuid();
            _factory.EnsureAdminPrincipal(subject, sid);
            return issuer.CreateAccessToken(subject, roles, adminSessionId: sid);
        }
        var msid = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(subject, msid, roles);
        return issuer.CreateAccessToken(subject, roles, mobileSessionId: msid);
    }

    private static object ValidCreate() => new
    {
        donorName = "Synthetic donor",
        donorPhone = "+94771234567",
        donorEmail = "private@example.test",
        collectionAddress = "Private collection address",
        collectionLatitude = 6.9,
        collectionLongitude = 79.8,
        deliveryMethod = 0,
        items = new[] { new { category = 0, name = "Rice", quantity = 2, unitOfMeasurement = "kg" } }
    };
}

/// <summary>Test-only repository double for HTTP/controller behavior; repository semantics are covered separately.</summary>
internal sealed class TestDonationRepository : IDonationRepository
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, Donation> _donations = [];

    public void Seed(Donation donation)
    {
        lock (_sync) _donations[donation.Id] = Copy(donation);
    }

    public Task<Donation?> GetByIdAsync(Guid donationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync) return Task.FromResult(_donations.TryGetValue(donationId, out var donation) ? Copy(donation) : null);
    }

    public Task<IReadOnlyList<Donation>> GetByDonorUserIdAsync(Guid donorUserId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync) return Task.FromResult<IReadOnlyList<Donation>>(_donations.Values
            .Where(donation => donation.DonorUserId == donorUserId).Select(Copy).ToArray());
    }

    public Task<IReadOnlyList<Donation>> GetForAdministrativeReviewAsync(DonationStatus? status = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync) return Task.FromResult<IReadOnlyList<Donation>>(_donations.Values
            .Where(donation => !status.HasValue || donation.Status == status.Value).Select(Copy).ToArray());
    }

    public Task CreateAsync(Donation donation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (!_donations.TryAdd(donation.Id, Copy(donation))) throw new InvalidOperationException("Duplicate test donation.");
        }
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) =>
        Save(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);

    public Task SaveAdministrativeReviewAsync(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken = default) =>
        Save(donation, expectedStatus, expectedUpdatedAtUtc, cancellationToken);

    private Task Save(Donation donation, DonationStatus expectedStatus, DateTime expectedUpdatedAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (!_donations.TryGetValue(donation.Id, out var current) || current.Status != expectedStatus
                || current.UpdatedAtUtc != expectedUpdatedAtUtc || donation.UpdatedAtUtc <= expectedUpdatedAtUtc)
                throw new DbUpdateConcurrencyException("Stale test repository update.");
            _donations[donation.Id] = Copy(donation);
        }
        return Task.CompletedTask;
    }

    private static Donation Copy(Donation source) => new()
    {
        Id = source.Id,
        DonorUserId = source.DonorUserId,
        DonorName = source.DonorName,
        DonorPhone = source.DonorPhone,
        DonorEmail = source.DonorEmail,
        CollectionAddress = source.CollectionAddress,
        CollectionLatitude = source.CollectionLatitude,
        CollectionLongitude = source.CollectionLongitude,
        DeliveryMethod = source.DeliveryMethod,
        Status = source.Status,
        ReviewReason = source.ReviewReason,
        CreatedAtUtc = source.CreatedAtUtc,
        UpdatedAtUtc = source.UpdatedAtUtc,
        Items = source.Items.Select(item => new DonationItem
        {
            Id = item.Id, DonationId = item.DonationId, Category = item.Category, Name = item.Name,
            Quantity = item.Quantity, UnitOfMeasurement = item.UnitOfMeasurement, Description = item.Description
        }).ToList(),
        StatusHistory = source.StatusHistory.Select(history => new DonationStatusHistory
        {
            Id = history.Id, DonationId = history.DonationId, PreviousStatus = history.PreviousStatus,
            NewStatus = history.NewStatus, ActorUserId = history.ActorUserId, Reason = history.Reason,
            TimestampUtc = history.TimestampUtc
        }).ToList()
    };
}

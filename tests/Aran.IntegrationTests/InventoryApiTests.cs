using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public sealed class InventoryApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private static readonly Guid AdminId = Guid.NewGuid();
    private readonly RescueLinkWebApplicationFactory _factory;

    public InventoryApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task InventoryRoutes_EnforceAuthenticationAndSharedAdminPolicy()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().PostAsJsonAsync("/api/rescuelink/admin/hubs", HubRequest())).StatusCode);
        var donor = Client(Token(Guid.NewGuid(), "donor"));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.PostAsJsonAsync("/api/rescuelink/admin/hubs", HubRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.GetAsync("/api/rescuelink/admin/hubs/00000000-0000-0000-0000-000000000001/inventory")).StatusCode);
    }

    [Fact]
    public async Task HubEndpoints_ListCreateUpdateAndProtectPrivateDetails()
    {
        var admin = AdminClient();
        var publicHub = Hub("Visible");
        _factory.InventoryRepository.Seed(publicHub);
        var list = await admin.GetAsync("/api/rescuelink/hubs");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listBody = await list.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Synthetic private address", listBody);
        Assert.DoesNotContain("private-hub@example.test", listBody);

        var create = await admin.PostAsJsonAsync("/api/rescuelink/admin/hubs", HubRequest());
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var createBody = await create.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Synthetic private address", createBody);
        using var json = JsonDocument.Parse(createBody);
        var id = json.RootElement.GetProperty("id").GetGuid();
        var update = await admin.PutAsJsonAsync($"/api/rescuelink/admin/hubs/{id}", new
        {
            name = "Updated hub", address = "Private replacement address", district = "Galle", isActive = true
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
    }

    [Fact]
    public async Task HubInventoryEndpoint_ReturnsInventoryForAuthorizedAdmin()
    {
        var admin = AdminClient();
        var hub = Hub("Inventory hub"); var item = Item(hub.Id, 7m);
        _factory.InventoryRepository.Seed(hub, item);
        var response = await admin.GetAsync($"/api/rescuelink/admin/hubs/{hub.Id}/inventory");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        var inventory = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(item.Id, inventory.GetProperty("id").GetGuid());
        Assert.Equal(hub.Id, inventory.GetProperty("reliefHubId").GetGuid());
        Assert.Equal(7m, inventory.GetProperty("availableQuantity").GetDecimal());
        Assert.Equal(0m, inventory.GetProperty("reservedQuantity").GetDecimal());
        Assert.Equal(0m, inventory.GetProperty("distributedQuantity").GetDecimal());
    }

    [Fact]
    public async Task ReceiptEndpoint_CreatesFirstInventoryItemAndRejectsCanonicalDuplicate()
    {
        var admin = AdminClient();
        var hub = Hub("First receipt hub");
        _factory.InventoryRepository.Seed(hub);
        var donation = Donation(Guid.NewGuid(), 5m);
        _factory.DonationRepository.Seed(donation);
        var request = ReceiptRequest(hub.Id, donation, "  op-ref-α  ", 5m);

        var receipt = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/receipts", request);
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);
        var body = await receipt.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var itemId = json.RootElement.GetProperty("inventoryItemId").GetGuid();
        Assert.NotEqual(Guid.Empty, itemId);
        var stock = await admin.GetAsync($"/api/rescuelink/admin/hubs/{hub.Id}/inventory");
        using var stockJson = JsonDocument.Parse(await stock.Content.ReadAsStringAsync());
        var stockItem = Assert.Single(stockJson.RootElement.EnumerateArray());
        Assert.Equal(itemId, stockItem.GetProperty("id").GetGuid());
        Assert.Equal(hub.Id, stockItem.GetProperty("reliefHubId").GetGuid());
        Assert.Equal(5m, stockItem.GetProperty("availableQuantity").GetDecimal());

        var duplicate = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/receipts",
            ReceiptRequest(hub.Id, donation, "OP-REF-Α", 1m));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.NotEqual(Guid.Empty, itemId);
    }

    [Fact]
    public async Task InventoryEndpoints_ReturnBadRequestForInvalidInputAndConflictForInsufficientStock()
    {
        var admin = AdminClient();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/rescuelink/admin/hubs", new { name = " ", address = "", district = "" })).StatusCode);

        var hub = Hub("Allocation hub"); var item = Item(hub.Id, 2m);
        _factory.InventoryRepository.Seed(hub, item);
        var approved = ReliefRequest(ReliefRequestStatus.Approved, 100m);
        SeedReliefRequest(approved);
        var insufficient = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/allocations", new
        {
            inventoryItemId = item.Id, reliefRequestId = approved.Id, quantity = 3m
        });
        Assert.Equal(HttpStatusCode.Conflict, insufficient.StatusCode);

        var unapproved = ReliefRequest(ReliefRequestStatus.Submitted, 100m);
        SeedReliefRequest(unapproved);
        var rejected = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/allocations", new
        {
            inventoryItemId = item.Id, reliefRequestId = unapproved.Id, quantity = 1m
        });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
    }

    [Fact]
    public async Task AllocationEndpoint_AllocatesForPersistedApprovedRequest()
    {
        var admin = AdminClient();
        var hub = Hub("Approved hub"); var item = Item(hub.Id, 10m);
        _factory.InventoryRepository.Seed(hub, item);
        var approved = ReliefRequest(ReliefRequestStatus.Approved, 5m);
        SeedReliefRequest(approved);
        var response = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/allocations", new
        {
            inventoryItemId = item.Id, reliefRequestId = approved.Id, quantity = 2m
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var allocationJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(item.Id, allocationJson.RootElement.GetProperty("inventoryItemId").GetGuid());
        Assert.Equal(approved.Id, allocationJson.RootElement.GetProperty("reliefRequestId").GetGuid());
        Assert.Equal(2m, allocationJson.RootElement.GetProperty("allocatedQuantity").GetDecimal());
        Assert.Equal((int)InventoryAllocationStatus.Allocated, allocationJson.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task TransferEndpoint_CreatesPendingTransferWithoutChangingStock()
    {
        var admin = AdminClient();
        var source = Hub("Transfer source"); var destination = Hub("Transfer destination"); var item = Item(source.Id, 6m);
        _factory.InventoryRepository.Seed(source, item);
        _factory.InventoryRepository.Seed(destination);
        var response = await admin.PostAsJsonAsync("/api/rescuelink/admin/inventory/transfers", new
        {
            sourceInventoryItemId = item.Id, sourceReliefHubId = source.Id,
            destinationReliefHubId = destination.Id, quantity = 2m
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var transferJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)InventoryTransferStatus.Pending, transferJson.RootElement.GetProperty("status").GetInt32());
        var stock = await admin.GetAsync($"/api/rescuelink/admin/hubs/{source.Id}/inventory");
        using var stockJson = JsonDocument.Parse(await stock.Content.ReadAsStringAsync());
        var sourceItem = Assert.Single(stockJson.RootElement.EnumerateArray());
        Assert.Equal(item.Id, sourceItem.GetProperty("id").GetGuid());
        Assert.Equal(source.Id, sourceItem.GetProperty("reliefHubId").GetGuid());
        Assert.Equal(6m, sourceItem.GetProperty("availableQuantity").GetDecimal());
    }

    private void SeedReliefRequest(ReliefRequest request)
    {
        _factory.EnsureAdminPrincipal(AdminId, Guid.NewGuid());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.ReliefRequests.Add(request);
        db.SaveChanges();
    }

    private HttpClient AdminClient() => Client(Token(AdminId, "admin"));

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

    private static object HubRequest() => new
    {
        name = "New hub", address = "Synthetic private address", district = "Colombo",
        contactEmail = "private-hub@example.test", latitude = 6.9m, longitude = 79.8m
    };

    private static ReliefHub Hub(string name) => new()
    {
        Id = Guid.NewGuid(), Name = name, Address = "Synthetic private address", District = "Colombo",
        ContactEmail = "private-hub@example.test", IsActive = true,
        CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
    };

    private static InventoryItem Item(Guid hubId, decimal available) => new()
    {
        Id = Guid.NewGuid(), ReliefHubId = hubId, Name = "Rice", Category = DonationCategory.Food,
        UnitOfMeasurement = "kg", AvailableQuantity = available, ReservedQuantity = 0m,
        DistributedQuantity = 0m, UpdatedAtUtc = DateTime.UtcNow
    };

    private static Donation Donation(Guid donorId, decimal quantity)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = donorId, DonorName = "Synthetic donor", DonorPhone = "+94770000000",
            CollectionAddress = "Private donor address", DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
            Status = DonationStatus.Accepted, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        };
        donation.Items.Add(new DonationItem
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, Category = DonationCategory.Food,
            Name = "Rice", Quantity = quantity, UnitOfMeasurement = "kg"
        });
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = null,
            NewStatus = DonationStatus.Pending, ActorUserId = donorId, TimestampUtc = donation.CreatedAtUtc
        });
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = DonationStatus.Pending,
            NewStatus = DonationStatus.Accepted, ActorUserId = AdminId, TimestampUtc = donation.UpdatedAtUtc
        });
        return donation;
    }

    private static object ReceiptRequest(Guid hubId, Donation donation, string reference, decimal quantity) => new
    {
        reliefHubId = hubId, donationId = donation.Id, donationItemId = donation.Items.Single().Id,
        receivedQuantity = quantity, receiptOperationReference = reference
    };

    private static ReliefRequest ReliefRequest(ReliefRequestStatus status, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), OwnerId = "test-owner", AffectedPersonCount = 1,
        LocationDescription = "Synthetic request location", Status = status,
        Items = [new ReliefRequestItem { Id = Guid.NewGuid(), Category = "Food", ItemName = "Rice", Unit = "kg", Quantity = quantity }]
    };
}

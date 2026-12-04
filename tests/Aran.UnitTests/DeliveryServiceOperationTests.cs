using System.Security.Claims;
using System.Reflection;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

/// <summary>Application service tests use only this class's isolated in-memory SQLite database.</summary>
public sealed class DeliveryServiceOperationTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly DeliveryRepository _repository;
    private readonly DonationRepository _donations;
    private readonly Guid _donorId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _otherId = Guid.NewGuid();
    private readonly Donation _donation;
    private readonly ReliefHub _hub;
    private readonly MutableTimeProvider _clock = new(At.AddHours(1));
    private readonly TestAuthorizationService _authorization = new();
    private readonly TestModuleAudit _audit = new();
    private readonly HttpContextAccessor _http = new();

    public DeliveryServiceOperationTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_donorId), User(_adminId), User(_otherId));
        _donation = Donation(_donorId);
        _hub = Hub();
        _db.Donations.Add(_donation);
        _db.ReliefHubs.Add(_hub);
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        _repository = new DeliveryRepository(_db);
        _donations = new DonationRepository(_db);
    }

    [Fact]
    public async Task CreateAndList_UseAdminAndAuthenticatedDonorIdentity()
    {
        Actor(_adminId);
        var created = await Service().AdminCreateDeliveryAsync(CreateRequest(assignDonor: true), _adminId);
        Assert.Equal(DeliveryStatus.Assigned, created.Status);
        Assert.Single(created.Items);
        Assert.Single(created.Assignments);
        Assert.Contains(_audit.Actions, x => x == "delivery_created");

        Actor(_donorId);
        var mine = await Service().GetMyDeliveriesAsync(_donorId);
        Assert.Single(mine);
        Assert.Equal(created.Id, mine[0].Id);
        Assert.DoesNotContain("CollectionAddress", System.Text.Json.JsonSerializer.Serialize(mine[0]));
        Assert.DoesNotContain("DonorPhone", System.Text.Json.JsonSerializer.Serialize(mine[0]));
    }

    [Fact]
    public async Task Create_RejectsMismatchedSubAndUnauthorizedAdmin()
    {
        Actor(_otherId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().AdminCreateDeliveryAsync(CreateRequest(), _adminId));

        Actor(_adminId);
        _authorization.AllowedPolicies.Remove("SharedAdmin");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().AdminCreateDeliveryAsync(CreateRequest(), _adminId));
        Assert.Empty(await _repository.GetByDonationIdAsync(_donation.Id));
    }

    [Fact]
    public async Task Create_FailsClosedForUnverifiedVolunteerAssignment()
    {
        Actor(_adminId);
        var request = CreateRequest();
        request.IntendedAssigneeUserId = _otherId;
        request.IntendedAssigneeType = DeliveryActorType.Volunteer;
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().AdminCreateDeliveryAsync(request, _adminId));
        Assert.Empty(await _repository.GetByDonationIdAsync(_donation.Id));
    }

    [Fact]
    public async Task GetById_AllowsDonationOwnerAndDeniesUnrelatedDonor()
    {
        Actor(_adminId);
        var delivery = await Service().AdminCreateDeliveryAsync(CreateRequest(), _adminId);
        Actor(_donorId);
        Assert.Equal(delivery.Id, (await Service().GetDeliveryByIdAsync(delivery.Id, _donorId)).Id);
        Actor(_adminId);
        Assert.Equal(delivery.Id, (await Service().GetDeliveryByIdAsync(delivery.Id, _adminId)).Id);
        Actor(_otherId);
        _authorization.AllowedPolicies.Remove("SharedAdmin");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetDeliveryByIdAsync(delivery.Id, _otherId));
    }

    [Fact]
    public async Task VolunteerReads_FailClosedAndDualRoleCannotReadVolunteerAssignment()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        _db.ChangeTracker.Clear();
        var assignment = await _db.DeliveryAssignments.SingleAsync(x => x.DeliveryId == delivery.Id);
        assignment.ActorType = DeliveryActorType.Volunteer;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        Actor(_donorId);
        _authorization.AllowedPolicies.Clear();
        _authorization.AllowedPolicies.Add("RescueLinkVolunteer");
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().GetMyDeliveriesAsync(_donorId));
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().GetDeliveryByIdAsync(delivery.Id, _donorId));

        // A dual-role principal may use the donor path only for a verified donor assignment.
        // The persisted volunteer assignment remains unavailable through either role.
        _authorization.AllowedPolicies.Add("RescueLinkDonor");
        Assert.Empty(await Service().GetMyDeliveriesAsync(_donorId));
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().GetDeliveryByIdAsync(delivery.Id, _donorId));
    }

    [Fact]
    public async Task AssignmentCanBeAcceptedOrRejectedByVerifiedDonationOwner()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        Actor(_donorId);
        var accepted = await Service().RespondToAssignmentAsync(delivery.Id,
            new DeliveryAcceptanceRequest { Accept = true }, _donorId);
        Assert.Equal(DeliveryStatus.Accepted, accepted.Status);
        Assert.Equal(DeliveryAssignmentStatus.Accepted, accepted.Assignments.Single().Status);

        var second = await CreateAssignedDeliveryAsync();
        Actor(_donorId);
        var rejected = await Service().RespondToAssignmentAsync(second.Id,
            new DeliveryAcceptanceRequest { Accept = false, RejectionReason = "  Cannot collect  " }, _donorId);
        Assert.Equal(DeliveryStatus.PendingAssignment, rejected.Status);
        Assert.Equal(DeliveryAssignmentStatus.Rejected, rejected.Assignments.Single().Status);
    }

    [Fact]
    public async Task PickupAndStatusUpdates_EnforceAssignmentAndTransitionSequence()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        Actor(_donorId);
        await Service().RespondToAssignmentAsync(delivery.Id, new DeliveryAcceptanceRequest { Accept = true }, _donorId);
        var itemId = delivery.Items.Single().Id;
        var picked = await Service().ConfirmPickupAsync(delivery.Id, new DeliveryPickupRequest
        {
            Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = 8m }]
        }, _donorId);
        Assert.Equal(DeliveryStatus.PickedUp, picked.Status);
        Assert.Equal(8m, picked.Items.Single().PickedUpQuantity);

        var transit = await Service().UpdateDeliveryStatusAsync(delivery.Id,
            new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, _donorId);
        Assert.Equal(DeliveryStatus.InTransit, transit.Status);
        var awaiting = await Service().UpdateDeliveryStatusAsync(delivery.Id,
            new UpdateDeliveryStatusRequest { Status = DeliveryStatus.AwaitingConfirmation }, _donorId);
        Assert.Equal(DeliveryStatus.AwaitingConfirmation, awaiting.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().ConfirmPickupAsync(delivery.Id,
            new DeliveryPickupRequest { Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = 1m }] }, _donorId));
    }

    [Fact]
    public async Task PickupAndStatusRejectWrongActorAndInvalidTransition()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        Actor(_otherId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().RespondToAssignmentAsync(delivery.Id,
            new DeliveryAcceptanceRequest { Accept = true }, _otherId));
        Actor(_donorId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().UpdateDeliveryStatusAsync(delivery.Id,
            new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, _donorId));
    }

    [Fact]
    public async Task ReceiptConfirmation_FailsClosedWithoutReceiverAndAtomicSettlementProviders()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        Actor(_donorId);
        var request = new ConfirmDeliveryRequest
        {
            ConfirmationOperationReference = "test-receipt-op",
            Items = [new DeliveryConfirmationItemRequest { DeliveryItemId = delivery.Items.Single().Id, ConfirmedReceivedQuantity = 0m }]
        };
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().ConfirmDeliveryReceiptAsync(delivery.Id, request, _donorId));
        var unchanged = await _repository.GetByIdAsync(delivery.Id);
        Assert.Equal(DeliveryStatus.Assigned, unchanged!.Status);
        Assert.Empty(unchanged.Confirmations);
    }

    [Fact]
    public async Task StatusUpdate_PropagatesStaleConcurrencyConflict()
    {
        var delivery = await CreateAssignedDeliveryAsync();
        Actor(_donorId);
        var service = Service(RacingDeliveryRepository.Wrap(_repository, _db));
        await service.RespondToAssignmentAsync(delivery.Id, new DeliveryAcceptanceRequest { Accept = true }, _donorId);
        var itemId = delivery.Items.Single().Id;
        await service.ConfirmPickupAsync(delivery.Id, new DeliveryPickupRequest
        {
            Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = 8m }]
        }, _donorId);
        var before = (await _repository.GetByIdAsync(delivery.Id))!;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdateDeliveryStatusAsync(delivery.Id,
            new UpdateDeliveryStatusRequest { Status = DeliveryStatus.InTransit }, _donorId));
        var after = (await _repository.GetByIdAsync(delivery.Id))!;
        Assert.Equal(before.Status, after.Status);
        Assert.Empty(await _repository.GetStatusHistoryAsync(delivery.Id).ContinueWith(t => t.Result.Where(x => x.NewStatus == DeliveryStatus.InTransit)));
    }

    private DeliveryService Service(IDeliveryRepository? repository = null) => new(repository ?? _repository,
        _donations, _db, _http, _authorization, _audit, _clock);

    private async Task<DeliveryResponse> CreateAssignedDeliveryAsync()
    {
        Actor(_adminId);
        return await Service().AdminCreateDeliveryAsync(CreateRequest(assignDonor: true), _adminId);
    }

    private CreateDeliveryRequest CreateRequest(bool assignDonor = false) => new()
    {
        RouteType = DeliveryRouteType.DonorToHub,
        DonationId = _donation.Id,
        DestinationReliefHubId = _hub.Id,
        IntendedAssigneeUserId = assignDonor ? _donorId : null,
        IntendedAssigneeType = assignDonor ? DeliveryActorType.Donor : null,
        Items = [new CreateDeliveryItemRequest { DonationItemId = _donation.Items.Single().Id, PlannedQuantity = 10m }]
    };

    private static Donation Donation(Guid donor) => new()
    {
        Id = Guid.NewGuid(), DonorUserId = donor, DonorName = "Synthetic donor", DonorPhone = "+94770000000",
        CollectionAddress = "Synthetic private pickup", DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
        Status = DonationStatus.Accepted, CreatedAtUtc = At.AddDays(-1), UpdatedAtUtc = At.AddDays(-1),
        Items = [new DonationItem { Id = Guid.NewGuid(), Category = DonationCategory.Food, Name = "Rice", Quantity = 20m, UnitOfMeasurement = "kg" }],
        StatusHistory = [new DonationStatusHistory { Id = Guid.NewGuid(), PreviousStatus = DonationStatus.Pending,
            NewStatus = DonationStatus.Accepted, ActorUserId = donor, TimestampUtc = At.AddDays(-1) }]
    };

    private static ReliefHub Hub() => new() { Id = Guid.NewGuid(), Name = "Synthetic Hub", Address = "Private hub address",
        District = "Colombo", IsActive = true, CreatedAtUtc = At.AddDays(-1), UpdatedAtUtc = At.AddDays(-1) };

    private static User User(Guid id) => new() { UserId = id, LoginIdentifier = $"{id:N}@test.local",
        NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL", AccountStatus = "active",
        CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) };

    private void Actor(Guid id) => _http.HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString("D"))], "test"))
    };

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private sealed class MutableTimeProvider(DateTime now) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(now); }

    private sealed class TestAuthorizationService : IAuthorizationService
    {
        public HashSet<string> AllowedPolicies { get; } = ["SharedAdmin", "RescueLinkDonor", "RescueLinkVolunteer"];
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(AllowedPolicies.Contains(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());
    }

    private sealed class TestModuleAudit : IModuleAudit
    {
        public List<string> Actions { get; } = [];
        public void Record(string module, string action, string actor, string? resourceId = null, string? detail = null) => Actions.Add(action);
    }

    public class RacingDeliveryRepository : DispatchProxy
    {
        public IDeliveryRepository Inner { get; set; } = null!;
        public AranDbContext Db { get; set; } = null!;
        private bool _race = true;
        public static IDeliveryRepository Wrap(IDeliveryRepository inner, AranDbContext db)
        {
            var proxy = Create<IDeliveryRepository, RacingDeliveryRepository>();
            var interceptor = (RacingDeliveryRepository)(object)proxy;
            interceptor.Inner = inner; interceptor.Db = db;
            return proxy;
        }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method is null || args is null) throw new InvalidOperationException("Repository proxy invocation was incomplete.");
            if (method.Name == nameof(IDeliveryRepository.SaveStatusTransitionAtomicallyAsync) && _race)
                return RaceStatusAsync((Guid)args[0]!, method, args);
            try { return method.Invoke(Inner, args); }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
        }
        private async Task RaceStatusAsync(Guid id, System.Reflection.MethodInfo method, object?[] args)
        {
            _race = false;
            var expected = (DateTime)args[5]!;
            var conflicting = expected.AddTicks(10);
            var changed = await Db.ReliefDeliveries.Where(x => x.Id == id && x.UpdatedAtUtc == expected)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAtUtc, conflicting));
            Assert.Equal(1, changed);
            try
            {
                await (Task)method.Invoke(Inner, args)!;
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        }
    }
}

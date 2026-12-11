using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Volunteers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.UnitTests;

/// <summary>Volunteer pickup-and-deliver task rules on an isolated in-memory SQLite database.</summary>
public sealed class VolunteerTaskServiceTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 10, 4, 0, 0, DateTimeKind.Utc);
    // Pickup in Nallur, drop-off in Jaffna town (about 1.6 km apart).
    private const double PickupLat = 9.6747, PickupLng = 80.0294, DropLat = 9.6615, DropLng = 80.0255;
    private static readonly IOptions<OtpOptions> Otp =
        Options.Create(new OtpOptions { HashingKey = Convert.ToBase64String(new byte[32]) });

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly Clock _clock = new(At);
    private readonly HttpContextAccessor _http = new();
    private readonly Guid _donor = Guid.NewGuid(), _volunteer = Guid.NewGuid(), _other = Guid.NewGuid(), _recipient = Guid.NewGuid();
    private readonly Guid _need = Guid.NewGuid();

    public VolunteerTaskServiceTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_donor), User(_volunteer), User(_other), User(_recipient));
        _db.UserProfiles.Add(new UserProfile { UserId = _recipient, DisplayName = "Recipient Person", MobileNumber = "+94770000001",
            CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) });
        _db.UserProfiles.Add(new UserProfile { UserId = _volunteer, DisplayName = "Vol Unteer",
            CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) });
        _db.ReliefRequests.Add(new ReliefRequest
        {
            Id = _need, OwnerId = _recipient.ToString("D"), AffectedPersonCount = 4, Urgency = ReliefUrgency.High,
            LocationDescription = "Hospital Road, Jaffna", Latitude = DropLat, Longitude = DropLng,
            Status = ReliefRequestStatus.Approved,
            Items = [new ReliefRequestItem { Category = "Food", ItemName = "Food packs", Unit = "packs", Quantity = 20 }]
        });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task VolunteerCollectionDonation_BecomesOpenTask_WithApproximateLocationOnly()
    {
        var taskId = await CreateTaskAsync();
        await GoOnlineAsync(_volunteer);

        var open = await Service().GetOpenTasksAsync(_volunteer, PickupLat, PickupLng);

        var task = Assert.Single(open);
        Assert.Equal(taskId, task.TaskId);
        Assert.Equal("Open", task.Stage);
        Assert.True(task.Pickup.IsApproximate);
        Assert.Null(task.Pickup.Address);
        Assert.Null(task.Pickup.ContactPhone);
        Assert.Null(task.Dropoff.ContactName);
        Assert.Equal("Nallur", task.Pickup.Area);
        Assert.True(task.IsUrgent);
    }

    [Fact]
    public async Task SelfDeliveryOrUnlinkedDonation_DoesNotCreateTask()
    {
        Assert.Null(await CreateTaskAsync(method: DonationDeliveryMethod.SelfDelivery));
        Assert.Null(await CreateTaskAsync(linkNeed: false));
    }

    [Fact]
    public async Task OpenTasks_RequireTheVolunteerToBeOnline()
    {
        await CreateTaskAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service().GetOpenTasksAsync(_volunteer, null, null));
        Assert.Contains("Go online", error.Message);
    }

    [Fact]
    public async Task Accept_LocksTaskToFirstVolunteer_AndUnlocksExactDetails()
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await GoOnlineAsync(_other);

        var accepted = await Service().AcceptAsync(_volunteer, taskId);
        Assert.Equal("Accepted", accepted.Stage);
        Assert.True(accepted.IsAssignedToMe);
        Assert.False(accepted.Pickup.IsApproximate);
        Assert.Equal("No. 42, Temple Road, Nallur", accepted.Pickup.Address);
        Assert.Equal("+94770000000", accepted.Pickup.ContactPhone);
        // The recipient stays hidden until the items are picked up.
        Assert.True(accepted.Dropoff.IsApproximate);
        Assert.Null(accepted.Dropoff.Address);
        Assert.Null(accepted.Dropoff.ContactName);
        Assert.Null(accepted.Dropoff.ContactPhone);
        Assert.Equal(accepted.AcceptedAtUtc + VolunteerTaskService.CollectWindow, accepted.CompleteByUtc);

        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => Service().AcceptAsync(_other, taskId));
        Assert.Contains("just taken", taken.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().GetTaskAsync(_other, taskId));
        Assert.Empty(await Service().GetOpenTasksAsync(_other, PickupLat, PickupLng));
    }

    [Fact]
    public async Task Accept_AllowsOnlyOneActiveTaskPerVolunteer()
    {
        var first = (await CreateTaskAsync())!.Value;
        var second = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Service().AcceptAsync(_volunteer, first);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service().AcceptAsync(_volunteer, second));
        Assert.Contains("active task", error.Message);
    }

    [Fact]
    public async Task UncollectedTask_IsReleasedAfterTwoHours()
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Service().AcceptAsync(_volunteer, taskId);

        _clock.Now = At + VolunteerTaskService.CollectWindow + TimeSpan.FromMinutes(1);
        await GoOnlineAsync(_other);
        var open = await Service().GetOpenTasksAsync(_other, PickupLat, PickupLng);

        Assert.Equal(taskId, Assert.Single(open).TaskId);
        var mine = await Service().GetMyTasksAsync(_volunteer);
        Assert.Empty(mine.Active);
        var cancelled = Assert.Single(mine.Cancelled);
        Assert.Contains("2 hours", cancelled.CancellationReason);
    }

    [Fact]
    public async Task ArrivedAtPickup_RequiresBeingWithin100Metres()
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Service().AcceptAsync(_volunteer, taskId);

        var far = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service().ArrivedAtPickupAsync(_volunteer, taskId, Location(PickupLat + 0.01, PickupLng)));
        Assert.Contains("100 m", far.Message);

        var near = await Service().ArrivedAtPickupAsync(_volunteer, taskId, Location(PickupLat + 0.0003, PickupLng));
        Assert.Equal("ArrivedAtPickup", near.Stage);
    }

    [Fact]
    public async Task FullJourney_PickupCodeThenRecipientCode_CompletesOnlyOnServerVerification()
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Service().AcceptAsync(_volunteer, taskId);
        await Service().ArrivedAtPickupAsync(_volunteer, taskId, Location(PickupLat, PickupLng));

        // Donor issues the pickup code (6 digits + QR); the volunteer verifies it.
        Actor(_donor);
        var credential = await Deliveries().IssuePickupCredentialAsync(taskId, _donor);
        Assert.Matches("^[0-9]{6}$", credential.Otp);
        var itemId = (await _db.DeliveryItems.AsNoTracking().SingleAsync(x => x.DeliveryId == taskId)).Id;
        _db.ChangeTracker.Clear();
        Actor(_volunteer);
        await Deliveries().VerifyPickupCredentialAsync(taskId,
            new VerifyPickupCredentialRequest { CredentialType = "otp", Credential = credential.Otp, ConfirmationOperationReference = "pickup-1",
                Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = 20m }] }, _volunteer);
        _db.ChangeTracker.Clear();
        var collected = await Service().GetTaskAsync(_volunteer, taskId);
        Assert.Equal("Collected", collected.Stage);
        // After pickup the recipient's exact location and contact are revealed.
        Assert.False(collected.Dropoff.IsApproximate);
        Assert.Equal("Recipient Person", collected.Dropoff.ContactName);

        // Recipient code is unavailable until the volunteer is on the way.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service().IssueDeliveryCodeAsync(_recipient, _need));
        await Service().StartDeliveryAsync(_volunteer, taskId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().IssueDeliveryCodeAsync(_other, _need));
        var code = await Service().IssueDeliveryCodeAsync(_recipient, _need);
        Assert.Matches("^[0-9]{6}$", code.Code);

        // Delivery proof needs arrival first.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service().DeliverAsync(_volunteer, taskId, new VolunteerDeliverRequest { Code = code.Code }));
        await Service().ArrivedAtDestinationAsync(_volunteer, taskId, Location(DropLat, DropLng));

        var wrong = code.Code == "000000" ? "111111" : "000000";
        var wrongError = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().DeliverAsync(_volunteer, taskId, new VolunteerDeliverRequest { Code = wrong }));
        Assert.Contains("4 tries left", wrongError.Message);

        var delivered = await Service().DeliverAsync(_volunteer, taskId,
            new VolunteerDeliverRequest { Code = code.Code, ClientRequestId = "offline-1" });
        Assert.Equal("Delivered", delivered.Stage);
        Assert.Equal(20m, Assert.Single(delivered.Items).DeliveredQuantity);

        // Idempotent retry (e.g. an offline queue re-sends) returns the completed task.
        var retry = await Service().DeliverAsync(_volunteer, taskId,
            new VolunteerDeliverRequest { Code = code.Code, ClientRequestId = "offline-1" });
        Assert.Equal("Delivered", retry.Stage);

        _db.ChangeTracker.Clear();
        var donation = await _db.Donations.SingleAsync(x => x.ReliefRequestId == _need);
        Assert.Equal(DonationStatus.Received, donation.Status);
        var mine = await Service().GetMyTasksAsync(_volunteer);
        Assert.Single(mine.Completed);
        Assert.Empty(mine.Active);
        var recipientView = await Service().GetRecipientDeliveryAsync(_recipient, _need);
        Assert.Equal("Delivered", recipientView!.Stage);
        Assert.Equal("Vol", recipientView.VolunteerFirstName);
    }

    [Fact]
    public async Task ReliefNeeds_ListApprovedRequestsWithoutOwnerDetails()
    {
        var needs = await Service().GetReliefNeedsAsync();
        var need = Assert.Single(needs);
        Assert.Equal(_need, need.ReliefRequestId);
        Assert.Equal("Jaffna", need.Area);
        Assert.DoesNotContain(_recipient.ToString("D"), System.Text.Json.JsonSerializer.Serialize(need));
        await Assert.ThrowsAsync<ValidationException>(() => Service().ValidateReliefNeedAsync(Guid.NewGuid()));
    }

    // ------------------------------------------------------------------ helpers

    private VolunteerTaskService Service() => new(_db, _clock, Otp);

    private DeliveryService Deliveries() => new(new DeliveryRepository(_db), new DonationRepository(_db), _db, _http,
        new AllowAll(), new NoAudit(), _clock, Otp);

    private async Task<Guid?> CreateTaskAsync(DonationDeliveryMethod method = DonationDeliveryMethod.VolunteerCollection, bool linkNeed = true)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = _donor, DonorName = "Donor Person", DonorPhone = "+94770000000",
            CollectionAddress = "No. 42, Temple Road, Nallur", CollectionLatitude = (decimal)PickupLat,
            CollectionLongitude = (decimal)PickupLng, DeliveryMethod = method, ReliefRequestId = linkNeed ? _need : null,
            Status = DonationStatus.Pending, CreatedAtUtc = At.AddHours(-1), UpdatedAtUtc = At.AddHours(-1),
            Items = [new DonationItem { Id = Guid.NewGuid(), Category = DonationCategory.Food, Name = "Food packs", Quantity = 20m, UnitOfMeasurement = "packs" }]
        };
        _db.Donations.Add(donation);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var id = await Service().CreateTaskForDonationAsync(donation.Id);
        _db.ChangeTracker.Clear();
        return id;
    }

    private async Task GoOnlineAsync(Guid volunteer)
    {
        await Service().SetPresenceAsync(volunteer, new VolunteerPresenceRequest { IsOnline = true, Latitude = PickupLat, Longitude = PickupLng });
        _db.ChangeTracker.Clear();
    }

    private static VolunteerLocationRequest Location(double lat, double lng) => new() { Latitude = lat, Longitude = lng };

    private static User User(Guid id) => new() { UserId = id, LoginIdentifier = $"{id:N}@test.local",
        NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL", AccountStatus = "active",
        CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) };

    private void Actor(Guid id) => _http.HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString("D"))], "test"))
    };

    public void Dispose() { _db.Dispose(); _connection.Dispose(); }

    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());
    }

    private sealed class NoAudit : IModuleAudit
    {
        public void Record(string module, string action, string actor, string? resourceId = null, string? detail = null) { }
    }
}

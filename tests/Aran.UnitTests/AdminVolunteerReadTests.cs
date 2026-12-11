using System.Security.Claims;
using System.Text.Json;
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

/// <summary>Read-only administrator volunteer monitoring on an isolated in-memory SQLite database.</summary>
public sealed class AdminVolunteerReadTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 10, 4, 0, 0, DateTimeKind.Utc);
    private const double PickupLat = 9.6747, PickupLng = 80.0294, DropLat = 9.6615, DropLng = 80.0255;
    private static readonly IOptions<OtpOptions> Otp =
        Options.Create(new OtpOptions { HashingKey = Convert.ToBase64String(new byte[32]) });

    // Fictional applicant text in the exact layout the mobile app writes.
    private const string FlutterReason = """
        Volunteer registration
        Name: Kavya Example
        Phone: +94771234567
        District: Jaffna
        DS Division: Nallur
        Address: 12 Sample Lane, Nallur
        Skills: First aid, Driving
        Vehicle: Motorbike
        Availability: Weekends
        Travel distance: 10 km
        ID: NIC 200012345678
        Emergency contact: Ravi Example (Brother) +94770000099
        """;

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly Clock _clock = new(At);
    private readonly HttpContextAccessor _http = new();
    private readonly Guid _donor = Guid.NewGuid(), _volunteer = Guid.NewGuid(), _other = Guid.NewGuid(), _recipient = Guid.NewGuid(), _admin = Guid.NewGuid();
    private readonly Guid _need = Guid.NewGuid();
    private readonly Guid _volunteerRole = Guid.NewGuid(), _providerRole = Guid.NewGuid();

    public AdminVolunteerReadTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Roles.AddRange(new Role { RoleId = _volunteerRole, RoleCode = "volunteer", Scope = "rescuelink" },
            new Role { RoleId = _providerRole, RoleCode = "service_provider", Scope = "nearfix" });
        _db.Users.AddRange(User(_donor), User(_volunteer), User(_other), User(_recipient), User(_admin));
        _db.UserProfiles.Add(Profile(_recipient, "Recipient Person"));
        _db.UserProfiles.Add(Profile(_volunteer, "Vol Unteer"));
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

    // ------------------------------------------------------------------ volunteer applications

    [Fact]
    public async Task Volunteers_ListEveryApplicationStatus_AndKeepApplicationAndAccountCountsSeparate()
    {
        var rejected = AddApplication(_volunteer, RoleApplicationStatus.Rejected, At.AddDays(-5), reviewed: At.AddDays(-4));
        var approved = AddApplication(_volunteer, RoleApplicationStatus.Approved, At.AddDays(-2), reviewed: At.AddDays(-1));
        var pending = AddApplication(_other, RoleApplicationStatus.Pending, At.AddDays(-1));
        var withdrawn = AddApplication(_donor, RoleApplicationStatus.Withdrawn, At.AddDays(-3));
        AddApplication(_recipient, RoleApplicationStatus.Pending, At, role: _providerRole);
        _db.UserRoles.Add(new UserRole { UserId = _volunteer, RoleId = _volunteerRole });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var all = await Service().GetVolunteersAsync(new AdminVolunteerQuery());
        Assert.Equal(4, all.TotalCount);
        Assert.Equal(3, all.DistinctVolunteerCount);
        Assert.Equal([pending, approved, withdrawn, rejected], all.Items.Select(x => x.ApplicationId));
        Assert.Equal(all.Items.Count, all.Items.Select(x => x.ApplicationId).Distinct().Count());

        var current = all.Items.Single(x => x.ApplicationId == approved);
        Assert.True(current.IsLatestApplication);
        Assert.True(current.HasVolunteerRole);
        Assert.Equal("Vol Unteer", current.DisplayName);
        Assert.Equal("active", current.AccountStatus);
        Assert.Equal(At.AddDays(-2), current.SubmittedAtUtc);
        Assert.Equal(At.AddDays(-1), current.ReviewedAtUtc);
        var old = all.Items.Single(x => x.ApplicationId == rejected);
        Assert.False(old.IsLatestApplication);
        Assert.Equal("Rejected", old.ApplicationStatus);

        var noProfile = all.Items.Single(x => x.ApplicationId == pending);
        Assert.Null(noProfile.DisplayName);
        Assert.False(noProfile.HasVolunteerRole);
        Assert.Null(noProfile.ReviewedAtUtc);
        Assert.False(noProfile.IsOnline);
        Assert.Null(noProfile.LastSeenAtUtc);
        Assert.Null(noProfile.ActiveTaskId);

        foreach (var (status, id) in new[] { ("Pending", pending), ("Approved", approved), ("Rejected", rejected), ("Withdrawn", withdrawn) })
        {
            var page = await Service().GetVolunteersAsync(new AdminVolunteerQuery { ApplicationStatus = status });
            Assert.Equal(id, Assert.Single(page.Items).ApplicationId);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(1, page.DistinctVolunteerCount);
        }
    }

    [Fact]
    public async Task Volunteers_PageBoundaries()
    {
        for (var i = 0; i < 3; i++) AddApplication(_other, RoleApplicationStatus.Rejected, At.AddDays(-i));
        await _db.SaveChangesAsync();

        var first = await Service().GetVolunteersAsync(new AdminVolunteerQuery { Page = 1, PageSize = 2 });
        var second = await Service().GetVolunteersAsync(new AdminVolunteerQuery { Page = 2, PageSize = 2 });
        var beyond = await Service().GetVolunteersAsync(new AdminVolunteerQuery { Page = 3, PageSize = 2 });
        Assert.Equal(2, first.Items.Count);
        Assert.Single(second.Items);
        Assert.Empty(beyond.Items);
        Assert.All([first, second, beyond], page => Assert.Equal(3, page.TotalCount));
        Assert.Empty(first.Items.Select(x => x.ApplicationId).Intersect(second.Items.Select(x => x.ApplicationId)));
    }

    [Fact]
    public async Task Volunteers_ReturnDeclaredDistrictAndAvailability_ButNoOtherApplicationText()
    {
        AddApplication(_volunteer, RoleApplicationStatus.Pending, At, FlutterReason);
        await _db.SaveChangesAsync();

        var item = Assert.Single((await Service().GetVolunteersAsync(new AdminVolunteerQuery())).Items);
        Assert.Equal(new AdminVolunteerDeclaredDetails("Jaffna", "Weekends"), item.ApplicantDeclared);
        var json = JsonSerializer.Serialize(item);
        foreach (var secret in new[] { "+94771234567", "200012345678", "Sample Lane", "Ravi", "+94770000099", "Nallur", "Kavya", "Reason" })
            Assert.DoesNotContain(secret, json);
    }

    [Theory]
    [InlineData("District: Jaffna\nAvailability: Weekdays", "Jaffna", "Weekdays")]
    [InlineData("District: Jaffna\r\nAvailability: Weekdays\r\n", "Jaffna", "Weekdays")]
    [InlineData("District: Jaffna\rAvailability: Weekdays", "Jaffna", "Weekdays")]
    [InlineData("  District:   Kandy  ", "Kandy", null)]
    [InlineData("Name: Someone", null, null)]
    [InlineData("District:\nAvailability:   ", null, null)]
    [InlineData("District: Jaffna\nDistrict: Kandy\nAvailability: Anytime", null, "Anytime")]
    [InlineData("I live near District: Jaffna", null, null)]
    [InlineData("district: jaffna\nAVAILABILITY: weekends", null, null)]
    [InlineData("DS Division: Nallur", null, null)]
    [InlineData("District: Jaff\u0001na", null, null)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void Parser_ReadsOnlyWellFormedSingleLabels(string? reason, string? district, string? availability)
        => Assert.Equal(new AdminVolunteerDeclaredDetails(district, availability), VolunteerApplicationDetailsParser.Parse(reason));

    [Fact]
    public void Parser_RejectsOverlongValuesAndOverlongText()
    {
        var limit = new string('a', VolunteerApplicationDetailsParser.MaxValueLength);
        Assert.Equal(limit, VolunteerApplicationDetailsParser.Parse("District: " + limit).District);
        Assert.Null(VolunteerApplicationDetailsParser.Parse("District: " + limit + "a").District);
        Assert.Null(VolunteerApplicationDetailsParser.Parse("District: Jaffna\n" + new string('x', 5000)).District);
    }

    [Fact]
    public async Task Volunteers_ShowPresenceActiveTaskAndCompletedCount()
    {
        AddApplication(_volunteer, RoleApplicationStatus.Approved, At);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var delivered = await DeliverAsync(20m);
        var active = (await CreateTaskAsync())!.Value;
        await Tasks().AcceptAsync(_volunteer, active);
        _db.ChangeTracker.Clear();

        var item = Assert.Single((await Service().GetVolunteersAsync(new AdminVolunteerQuery())).Items);
        Assert.True(item.IsOnline);
        Assert.NotNull(item.LastSeenAtUtc);
        Assert.Equal(active, item.ActiveTaskId);
        Assert.Equal(1, item.CompletedTaskCount);
        Assert.NotEqual(delivered, item.ActiveTaskId);
    }

    // ------------------------------------------------------------------ tasks

    [Fact]
    public async Task Tasks_IncludeOnlyVolunteerCollectionTasks()
    {
        var task = (await CreateTaskAsync())!.Value;
        Assert.Null(await CreateTaskAsync(DonationDeliveryMethod.SelfDelivery));
        var hubRoute = SeedDelivery(DeliveryRouteType.DonorToHub, null);
        var donorAssigned = SeedDelivery(DeliveryRouteType.DonorToRecipient, DeliveryActorType.Donor);

        var page = await Service().GetTasksAsync(new AdminVolunteerTaskQuery());
        Assert.Equal(task, Assert.Single(page.Items).TaskId);
        Assert.Equal(1, page.TotalCount);
        Assert.Null(await Service().GetTaskAsync(hubRoute));
        Assert.Null(await Service().GetTaskAsync(donorAssigned));
        Assert.Null(await Service().GetTaskAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Tasks_DistinguishOpenTasksFromAcceptedAssignments_AndFilterByStage()
    {
        var open = (await CreateTaskAsync())!.Value;
        var taken = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Tasks().AcceptAsync(_volunteer, taken);
        _db.ChangeTracker.Clear();

        var openRow = Assert.Single((await Service().GetTasksAsync(new AdminVolunteerTaskQuery { Stage = "Open" })).Items);
        Assert.Equal(open, openRow.TaskId);
        Assert.True(openRow.IsOpen);
        Assert.Null(openRow.VolunteerUserId);
        Assert.Null(openRow.AcceptedAtUtc);
        Assert.Null(openRow.CollectByUtc);
        Assert.Equal("Nallur", openRow.PickupArea);
        Assert.Equal("Jaffna", openRow.DropoffArea);
        Assert.Equal("NotConfirmed", openRow.ReceiverConfirmation);

        var acceptedRow = Assert.Single((await Service().GetTasksAsync(new AdminVolunteerTaskQuery { Stage = "Accepted" })).Items);
        Assert.Equal(taken, acceptedRow.TaskId);
        Assert.False(acceptedRow.IsOpen);
        Assert.Equal(_volunteer, acceptedRow.VolunteerUserId);
        Assert.Equal("Vol Unteer", acceptedRow.VolunteerDisplayName);
        Assert.InRange(acceptedRow.AcceptedAtUtc!.Value, At, At.AddSeconds(1));
        Assert.Equal(acceptedRow.AcceptedAtUtc + VolunteerTaskService.CollectWindow, acceptedRow.CollectByUtc);
        Assert.False(acceptedRow.CollectionOverdue);
        Assert.Null(acceptedRow.DeliveredAtUtc);
        // Acceptance is not delivery and not receiver confirmation.
        Assert.Equal("NotConfirmed", acceptedRow.ReceiverConfirmation);
        Assert.False(acceptedRow.IsPartialDelivery);

        Assert.Empty((await Service().GetTasksAsync(new AdminVolunteerTaskQuery { Stage = "Delivered" })).Items);
        var json = JsonSerializer.Serialize(await Service().GetTaskAsync(taken));
        foreach (var secret in new[] { "Temple Road", "+94770000000", "Donor Person", "Hospital Road", "9.6747", "80.0294" })
            Assert.DoesNotContain(secret, json);
    }

    [Fact]
    public async Task Tasks_PageBoundaries()
    {
        for (var i = 0; i < 3; i++) await CreateTaskAsync();
        var second = await Service().GetTasksAsync(new AdminVolunteerTaskQuery { Page = 2, PageSize = 2 });
        var beyond = await Service().GetTasksAsync(new AdminVolunteerTaskQuery { Page = 3, PageSize = 2 });
        Assert.Single(second.Items);
        Assert.Empty(beyond.Items);
        Assert.Equal(3, beyond.TotalCount);
    }

    [Fact]
    public void StageFilter_MatchesTheExistingStageMapping()
    {
        foreach (var status in Enum.GetValues<DeliveryStatus>())
        foreach (var pickupArrived in new DateTime?[] { null, At })
        foreach (var destinationArrived in new DateTime?[] { null, At })
        {
            var delivery = new ReliefDelivery { Status = status, PickupArrivedAtUtc = pickupArrived, DestinationArrivedAtUtc = destinationArrived };
            var stage = VolunteerTaskService.StageOf(delivery);
            foreach (var candidate in AdminVolunteerReadService.Stages)
                Assert.Equal(candidate == stage, AdminVolunteerReadService.StageFilter(candidate).Compile()(delivery));
        }
    }

    [Fact]
    public async Task TaskDetail_ReportsQuantitiesHistoryAndPartialReceiverConfirmation()
    {
        var taskId = await DeliverAsync(15m);

        var detail = (await Service().GetTaskAsync(taskId))!;
        Assert.Equal("Delivered", detail.Summary.Stage);
        Assert.True(detail.Summary.IsPartialDelivery);
        Assert.Equal("PartiallyConfirmed", detail.Summary.ReceiverConfirmation);
        Assert.NotNull(detail.Summary.DeliveredAtUtc);
        Assert.NotNull(detail.Summary.PickedUpAtUtc);
        Assert.Null(detail.Summary.CollectByUtc);

        var item = Assert.Single(detail.Items);
        Assert.Equal(20m, item.PlannedQuantity);
        Assert.Equal(20m, item.PickedUpQuantity);
        Assert.Equal(15m, item.ConfirmedQuantity);
        Assert.Equal(5m, item.MissingQuantity);
        Assert.Equal(new AdminReceiverConfirmationSummary("PartiallyConfirmed", detail.ReceiverConfirmation.ConfirmedAtUtc, 1, 15m, 5m),
            detail.ReceiverConfirmation);

        var assignment = Assert.Single(detail.Assignments);
        Assert.Equal(_volunteer, assignment.VolunteerUserId);
        Assert.Equal("Accepted", assignment.Status);
        Assert.False(assignment.IsCurrent);

        Assert.Equal("task_opened", detail.History[0].Reason);
        Assert.Equal("Donor", detail.History[0].ActorRole);
        Assert.Null(detail.History[0].PreviousStatus);
        var accepted = detail.History.Single(x => x.Reason == "task_accepted");
        Assert.Equal(("PendingAssignment", "Accepted", "Volunteer"), (accepted.PreviousStatus, accepted.NewStatus, accepted.ActorRole));
        Assert.Equal("Delivered", detail.History[^1].NewStatus);
        Assert.Equal(detail.History.OrderBy(x => x.TimestampUtc), detail.History);
        Assert.DoesNotContain(_recipient.ToString("D"), JsonSerializer.Serialize(detail));
    }

    [Fact]
    public async Task TaskDetail_ReleasedAssignmentStaysInHistory()
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Tasks().AcceptAsync(_volunteer, taskId);
        await Tasks().ReleaseAsync(_volunteer, taskId);
        _db.ChangeTracker.Clear();

        var detail = (await Service().GetTaskAsync(taskId))!;
        Assert.Equal("Open", detail.Summary.Stage);
        Assert.Null(detail.Summary.VolunteerUserId);
        var assignment = Assert.Single(detail.Assignments);
        Assert.Equal(("Cancelled", "Released by volunteer.", false), (assignment.Status, assignment.EndReason, assignment.IsCurrent));
        Assert.Contains(detail.History, x => x.Reason == "task_released");
    }

    [Fact]
    public async Task Reads_DoNotMutate_EvenWhenACollectionWindowHasExpired()
    {
        AddApplication(_volunteer, RoleApplicationStatus.Approved, At);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Tasks().AcceptAsync(_volunteer, taskId);
        _db.ChangeTracker.Clear();
        _clock.Now = At + VolunteerTaskService.CollectWindow + TimeSpan.FromMinutes(5);
        var before = await SnapshotAsync();

        var row = Assert.Single((await Service().GetTasksAsync(new AdminVolunteerTaskQuery())).Items);
        var detail = await Service().GetTaskAsync(taskId);
        var volunteer = Assert.Single((await Service().GetVolunteersAsync(new AdminVolunteerQuery())).Items);

        Assert.Equal("Accepted", row.Stage);
        Assert.True(row.CollectionOverdue);
        Assert.True(detail!.Assignments.Single().IsCurrent);
        Assert.Equal(taskId, volunteer.ActiveTaskId);
        Assert.Empty(_db.ChangeTracker.Entries());
        Assert.Equal(before, await SnapshotAsync());
    }

    // ------------------------------------------------------------------ helpers

    private AdminVolunteerReadService Service() => new(_db, _clock);

    private VolunteerTaskService Tasks() => new(_db, _clock, Otp);

    private DeliveryService Deliveries() => new(new DeliveryRepository(_db), new DonationRepository(_db), _db, _http,
        new AllowAll(), new NoAudit(), _clock, Otp);

    private async Task<string> SnapshotAsync()
    {
        _db.ChangeTracker.Clear();
        var deliveries = await _db.ReliefDeliveries.AsNoTracking().Select(x => new { x.Id, x.Status, x.UpdatedAtUtc }).ToListAsync();
        var assignments = await _db.DeliveryAssignments.AsNoTracking().Select(x => new { x.Id, x.Status }).ToListAsync();
        var history = await _db.DeliveryStatusHistory.AsNoTracking().CountAsync();
        var applications = await _db.RoleApplications.AsNoTracking().Select(x => new { x.ApplicationId, x.Status, x.UpdatedAt }).ToListAsync();
        var presence = await _db.VolunteerPresence.AsNoTracking().Select(x => new { x.UserId, x.IsOnline, x.UpdatedAtUtc }).ToListAsync();
        return JsonSerializer.Serialize(new { deliveries, assignments, history, applications, presence });
    }

    private Guid AddApplication(Guid user, RoleApplicationStatus status, DateTime created, string reason = "Volunteer registration",
        DateTime? reviewed = null, Guid? role = null)
    {
        var decided = status is RoleApplicationStatus.Approved or RoleApplicationStatus.Rejected;
        DateTime? reviewedAt = decided ? reviewed ?? created.AddHours(1) : null;
        var id = Guid.NewGuid();
        _db.RoleApplications.Add(new RoleApplication
        {
            ApplicationId = id, UserId = user, RoleId = role ?? _volunteerRole, Reason = reason, Status = status,
            ReviewedBy = decided ? _admin : null, ReviewNotes = status == RoleApplicationStatus.Rejected ? "Not eligible." : null,
            ReviewedAt = reviewedAt, CreatedAt = created, UpdatedAt = reviewedAt ?? created
        });
        return id;
    }

    private Guid SeedDelivery(DeliveryRouteType route, DeliveryActorType? assignee)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = _donor, DonorName = "Donor Person", DonorPhone = "+94770000000",
            CollectionAddress = "No. 42, Temple Road, Nallur", CollectionLatitude = (decimal)PickupLat, CollectionLongitude = (decimal)PickupLng,
            DeliveryMethod = DonationDeliveryMethod.VolunteerCollection, ReliefRequestId = _need,
            Status = DonationStatus.Pending, CreatedAtUtc = At, UpdatedAtUtc = At
        };
        var delivery = new ReliefDelivery
        {
            Id = Guid.NewGuid(), RouteType = route, DonationId = donation.Id, ReliefRequestId = _need,
            Status = DeliveryStatus.PendingAssignment, CreatedByActorUserId = _donor, CreatedAtUtc = At, UpdatedAtUtc = At
        };
        if (assignee is DeliveryActorType type)
            delivery.Assignments.Add(new DeliveryAssignment
            {
                Id = Guid.NewGuid(), DeliveryId = delivery.Id, AssignedActorUserId = _donor, ActorType = type,
                AssignedByUserId = _other, Status = DeliveryAssignmentStatus.Pending, AssignedAtUtc = At
            });
        _db.Donations.Add(donation);
        _db.ReliefDeliveries.Add(delivery);
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return delivery.Id;
    }

    private async Task<Guid?> CreateTaskAsync(DonationDeliveryMethod method = DonationDeliveryMethod.VolunteerCollection)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = _donor, DonorName = "Donor Person", DonorPhone = "+94770000000",
            CollectionAddress = "No. 42, Temple Road, Nallur", CollectionLatitude = (decimal)PickupLat,
            CollectionLongitude = (decimal)PickupLng, DeliveryMethod = method, ReliefRequestId = _need,
            Status = DonationStatus.Pending, CreatedAtUtc = At.AddHours(-1), UpdatedAtUtc = At.AddHours(-1),
            Items = [new DonationItem { Id = Guid.NewGuid(), Category = DonationCategory.Food, Name = "Food packs", Quantity = 20m, UnitOfMeasurement = "packs" }]
        };
        _db.Donations.Add(donation);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var id = await Tasks().CreateTaskForDonationAsync(donation.Id);
        _db.ChangeTracker.Clear();
        return id;
    }

    // Drives a real task through the existing volunteer flow up to recipient-confirmed delivery.
    private async Task<Guid> DeliverAsync(decimal deliveredQuantity)
    {
        var taskId = (await CreateTaskAsync())!.Value;
        await GoOnlineAsync(_volunteer);
        await Tasks().AcceptAsync(_volunteer, taskId);
        await Tasks().ArrivedAtPickupAsync(_volunteer, taskId, Location(PickupLat, PickupLng));
        Actor(_donor);
        var credential = await Deliveries().IssuePickupCredentialAsync(taskId, _donor);
        var itemId = (await _db.DeliveryItems.AsNoTracking().SingleAsync(x => x.DeliveryId == taskId)).Id;
        _db.ChangeTracker.Clear();
        Actor(_volunteer);
        await Deliveries().VerifyPickupCredentialAsync(taskId,
            new VerifyPickupCredentialRequest { CredentialType = "otp", Credential = credential.Otp, ConfirmationOperationReference = $"pickup-{taskId:N}",
                Items = [new DeliveryPickupItemRequest { DeliveryItemId = itemId, PickedUpQuantity = 20m }] }, _volunteer);
        _db.ChangeTracker.Clear();
        await Tasks().StartDeliveryAsync(_volunteer, taskId);
        var code = await Tasks().IssueDeliveryCodeAsync(_recipient, _need);
        await Tasks().ArrivedAtDestinationAsync(_volunteer, taskId, Location(DropLat, DropLng));
        await Tasks().DeliverAsync(_volunteer, taskId, new VolunteerDeliverRequest
        {
            Code = code.Code, Items = [new VolunteerDeliveredItem { DeliveryItemId = itemId, Quantity = deliveredQuantity }]
        });
        _db.ChangeTracker.Clear();
        return taskId;
    }

    private async Task GoOnlineAsync(Guid volunteer)
    {
        await Tasks().SetPresenceAsync(volunteer, new VolunteerPresenceRequest { IsOnline = true, Latitude = PickupLat, Longitude = PickupLng });
        _db.ChangeTracker.Clear();
    }

    private static VolunteerLocationRequest Location(double lat, double lng) => new() { Latitude = lat, Longitude = lng };

    private static User User(Guid id) => new() { UserId = id, LoginIdentifier = $"{id:N}@test.local",
        NormalizedLoginIdentifier = $"{id:N}@TEST.LOCAL", AccountStatus = "active",
        CreatedAt = new DateTimeOffset(At), UpdatedAt = new DateTimeOffset(At) };

    private static UserProfile Profile(Guid id, string name) => new() { UserId = id, DisplayName = name,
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

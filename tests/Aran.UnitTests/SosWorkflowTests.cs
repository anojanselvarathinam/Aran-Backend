using System.Net;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Controllers;
using Aran.Api.Modules.RescueLink.Sos;
using Aran.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.UnitTests;

public sealed class SosWorkflowTests : IDisposable
{
    private readonly SqliteConnection _connection = new($"Data Source=Sos-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=30");
    private readonly AranDbContext _db;
    private readonly GuestService _guests;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly EmergencyReceiverOptions _receiver = new() { PhoneNumber = "0712345678" };

    public SosWorkflowTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _db = new(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
        _db.Database.EnsureCreated();
        _db.Users.Add(new User { UserId = _userId, LoginIdentifier = "sos@test.local", NormalizedLoginIdentifier = "SOS@TEST.LOCAL", AccountStatus = "active", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        _db.SaveChanges();
        _guests = new GuestService(_db, TimeProvider.System);
    }

    [Fact]
    public async Task RegisteredSubmissionAcceptsMissingLocationAndRetriesIdempotently()
    {
        var controller = RegisteredController(_userId, "donor");
        var dto = new SosSubmitDto { ClientRequestId = Guid.NewGuid(), IsForSelf = true, EmergencyCategory = "Medical", Description = "Need assistance" };

        var first = Assert.IsType<ObjectResult>(await controller.Submit(dto, default));
        Assert.Equal((int)HttpStatusCode.Created, first.StatusCode);
        var receipt = Assert.IsType<SosSubmitResponse>(first.Value);
        Assert.Equal("Received", receipt.ServerReceiptStatus);
        Assert.Equal("+94712345678", receipt.DemonstrationReceiverNumber);
        Assert.Contains("location unavailable", receipt.CompactSmsPayload);
        Assert.Single(await _db.SosRequests.ToListAsync());
        Assert.Single(await _db.SosRequestHistory.ToListAsync());
        Assert.Single(await _db.AuditLogs.ToListAsync());
        Assert.Null((await _db.SosRequests.SingleAsync()).ReporterPhone);

        var retry = Assert.IsType<OkObjectResult>(await controller.Submit(dto, default));
        Assert.True(Assert.IsType<SosSubmitResponse>(retry.Value).Replayed);
        Assert.Single(await _db.SosRequests.ToListAsync());

        var conflict = Assert.IsType<ConflictObjectResult>(await controller.Submit(
            new SosSubmitDto { ClientRequestId = dto.ClientRequestId, IsForSelf = true, Description = "A different payload" }, default));
        Assert.Equal(409, conflict.StatusCode);
    }

    [Theory]
    [InlineData("normal_user")]
    [InlineData("service_provider")]
    [InlineData("donor")]
    [InlineData("volunteer")]
    public async Task SosWorksForEveryRegisteredMobileRole(string role)
    {
        var result = await RegisteredController(_userId, role).Submit(new SosSubmitDto { ClientRequestId = Guid.NewGuid() }, default);
        Assert.Equal((int)HttpStatusCode.Created, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task GuestSosWorksAfterThreeEligibleRequestsWithoutConsumingQuota()
    {
        var guest = await _guests.CreateAsync(new GuestCreateRequest
        {
            AgreementAccepted = true,
            AgreementVersion = GuestService.AgreementVersion
        }, default);
        for (var i = 0; i < 3; i++)
            await _guests.AcceptAsync(guest.SessionToken, $"eligible-{i}", "eligible", new string('A', 64), GuestRequestKind.EligibleNonEmergency,
                (_, _) => Task.FromResult(new GuestAcceptance(true, $"eligible-{i}")), default);

        var controller = new SosController(_db, _guests, TimeProvider.System, Options.Create(new EmergencyReceiverOptions()), Audit(), new NoSmsSender());
        SetPrincipal(controller, new ClaimsPrincipal(new ClaimsIdentity([new Claim("guest_id", guest.GuestId.ToString())], "Guest")));
        controller.ControllerContext.HttpContext.Request.Headers.Authorization = $"Guest {guest.SessionToken}";
        Assert.IsType<OkObjectResult>(await controller.Submit(new SosSubmitDto { ClientRequestId = Guid.NewGuid() }, default));
        Assert.Equal(3, (await _guests.RestoreAsync(guest.SessionToken, default)).Usage.Used);
        Assert.Equal(4, await _db.GuestRequestUsage.CountAsync());
    }

    [Fact]
    public async Task EmergencyContactsAreOwnerScopedValidatedDeduplicatedAndSelectable()
    {
        var contacts = new EmergencyContactsController(_db, TimeProvider.System, Audit());
        SetPrincipal(contacts, UserPrincipal(_userId));
        var dto = new EmergencyContactDto { Name = "Maya", PhoneNumber = "712345678", Relationship = "Family", NotifyOnSos = true };
        var created = Assert.IsType<ObjectResult>(await contacts.Create(dto, default));
        Assert.Equal(201, created.StatusCode);
        var response = Assert.IsType<EmergencyContactResponse>(created.Value);
        Assert.Equal("+94712345678", response.PhoneNumber);
        Assert.IsType<ConflictObjectResult>(await contacts.Create(dto, default));

        var request = new SosSubmitDto { ClientRequestId = Guid.NewGuid(), SelectedEmergencyContactIds = [response.Id] };
        var submit = Assert.IsType<ObjectResult>(await RegisteredController(_userId, "volunteer").Submit(request, default));
        var body = Assert.IsType<SosSubmitResponse>(submit.Value);
        Assert.Equal("PreparedForDevice", body.PersonalSmsStatus);
        Assert.Equal("+94712345678", Assert.Single(body.PersonalSmsRecipients).PhoneNumber);
        var tracked = RegisteredController(_userId, "volunteer");
        Assert.IsType<OkObjectResult>(await tracked.CommunicationStatus(body.Id, new SosCommunicationStatusDto("PersonalContacts", "ComposerOpened"), default));
        Assert.IsType<OkObjectResult>(await tracked.CommunicationStatus(body.Id, new SosCommunicationStatusDto("PersonalContacts", "SubmittedByDevice"), default));
        Assert.Equal("SubmittedByDevice", (await _db.SosRequests.SingleAsync(x => x.Id == body.Id)).PersonalSmsStatus);

        var other = new EmergencyContactsController(_db, TimeProvider.System, Audit());
        SetPrincipal(other, UserPrincipal(Guid.NewGuid()));
        Assert.IsType<NotFoundResult>(await other.Delete(response.Id, default));
        Assert.IsType<NoContentResult>(await contacts.Delete(response.Id, default));
        var replay = Assert.IsType<OkObjectResult>(await RegisteredController(_userId, "volunteer").Submit(request, default));
        var replayBody = Assert.IsType<SosSubmitResponse>(replay.Value);
        Assert.True(replayBody.Replayed);
        Assert.Equal("+94712345678", Assert.Single(replayBody.PersonalSmsRecipients).PhoneNumber);
        Assert.IsType<BadRequestObjectResult>(await contacts.Create(new EmergencyContactDto { Name = "Bad", PhoneNumber = "123" }, default));
    }

    [Fact]
    public async Task RequestDetailsArePrivateAndAdminReviewAndCorrectionAreHistoried()
    {
        var submitted = Assert.IsType<ObjectResult>(await RegisteredController(_userId, "normal_user").Submit(
            new SosSubmitDto { ClientRequestId = Guid.NewGuid(), Latitude = 6.9271, Longitude = 79.8612, LocationDescription = "Colombo" }, default));
        var receipt = Assert.IsType<SosSubmitResponse>(submitted.Value);
        var owner = RegisteredController(Guid.NewGuid(), "normal_user");
        Assert.IsType<NotFoundResult>(await owner.MineById(receipt.Id, default));

        var admin = new AdminSosController(_db, TimeProvider.System, Audit());
        SetPrincipal(admin, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test")));
        Assert.IsType<OkObjectResult>(await admin.Review(receipt.Id, new SosAdminReviewDto { Status = "UnderReview", Note = "Human review started" }, default));
        Assert.IsType<OkObjectResult>(await admin.CorrectLocation(receipt.Id, new SosLocationCorrectionDto { Latitude = 6.9, Longitude = 79.8, Reason = "Confirmed by caller" }, default));
        var persisted = await _db.SosRequests.SingleAsync(x => x.Id == receipt.Id);
        Assert.Equal(6.9271, persisted.Latitude);
        Assert.Equal(6.9, persisted.CorrectedLatitude);
        Assert.Equal(3, await _db.SosRequestHistory.CountAsync(x => x.SosRequestId == receipt.Id));
        Assert.Contains(typeof(AdminSosController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(), x => x.Policy == "Admin");
    }

    [Fact]
    public void SubmissionValidationAllowsLocationToBeAbsentButRequiresCoordinatePairsAndPersonName()
    {
        Assert.Empty(Validate(new SosSubmitDto { ClientRequestId = Guid.NewGuid() }));
        Assert.NotEmpty(Validate(new SosSubmitDto { ClientRequestId = Guid.NewGuid(), Latitude = 1 }));
        Assert.NotEmpty(Validate(new SosSubmitDto { ClientRequestId = Guid.NewGuid(), IsForSelf = false }));
    }

    private SosController RegisteredController(Guid userId, string role)
    {
        var controller = new SosController(_db, _guests, TimeProvider.System, Options.Create(_receiver), Audit(), new NoSmsSender());
        SetPrincipal(controller, new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", userId.ToString()), new Claim("msid", Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role)
        ], "Bearer")));
        return controller;
    }
    private static ClaimsPrincipal UserPrincipal(Guid userId) => new(new ClaimsIdentity([new Claim("sub", userId.ToString()), new Claim("msid", Guid.NewGuid().ToString())], "Bearer"));
    private IAuditLogWriter Audit() => new AuditLogService(_db, TimeProvider.System);
    private static void SetPrincipal(ControllerBase controller, ClaimsPrincipal principal)
    {
        var context = new DefaultHttpContext { User = principal };
        controller.ControllerContext = new ControllerContext { HttpContext = context };
    }
    private static List<ValidationResult> Validate(object dto)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(dto, new ValidationContext(dto), results, validateAllProperties: true);
        return results;
    }
    public void Dispose() { _db.Dispose(); _connection.Dispose(); }
}

internal sealed class NoSmsSender : ISosSmsSender
{
    public bool IsConfigured => false;
    public Task<bool> SendAsync(string toPhone, string message, CancellationToken ct) => Task.FromResult(false);
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Aran.Api.Modules.RescueLink.Relief;
using Xunit;

namespace Aran.UnitTests;

public sealed class GuestManagementTests : IDisposable
{
    private readonly SqliteConnection connection = new($"Data Source=Guests-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=30");
    private readonly AranDbContext db;
    private readonly Clock clock = new();
    private readonly GuestService service;
    private const string Fingerprint = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    public GuestManagementTests()
    {
        connection.Open();
        SqliteTestCompatibility.Register(connection);
        db = Context(connection);
        db.Database.EnsureCreated();
        service = new(db, clock);
    }

    private static AranDbContext Context(SqliteConnection c) => new(new DbContextOptionsBuilder<AranDbContext>()
        .UseSqlite(c).AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
    private Task<GuestQuotaResult> Accept(string token, string key, GuestRequestKind kind = GuestRequestKind.EligibleNonEmergency, string feature = "test-feature") =>
        service.AcceptAsync(token, key, feature, Fingerprint, kind, (_, _) => Task.FromResult(new GuestAcceptance(true, key)), default);
    private static GuestCreateRequest Agreement() => new()
    {
        AgreementAccepted = true,
        AgreementVersion = GuestService.AgreementVersion
    };

    [Fact]
    public async Task CreatesUniqueGuestsAndStoresOnlyHashesAndRestoresWithoutUsage()
    {
        var first = await service.CreateAsync(Agreement(), default);
        var second = await service.CreateAsync(Agreement(), default);
        Assert.NotEqual(first.GuestId, second.GuestId);
        Assert.NotEqual(first.SessionToken, second.SessionToken);
        Assert.Equal("Guest", first.TokenType);
        var session = await db.GuestSessions.AsNoTracking().SingleAsync(x => x.GuestId == first.GuestId);
        Assert.Equal(64, session.TokenHash.Length);
        Assert.NotEqual(first.SessionToken, session.TokenHash);
        Assert.Equal(first.ExpiresAtUtc, session.ExpiresAtUtc);
        var restored = await service.RestoreAsync(first.SessionToken, default);
        Assert.Equal(first.GuestId, restored.GuestId);
        Assert.Equal(new GuestUsageResponse(0, 3, false), restored.Usage);
    }

    [Fact]
    public async Task AgreementIsRequiredBeforeGuestIdentityCreation()
    {
        await Assert.ThrowsAsync<GuestRequestException>(() => service.CreateAsync(new GuestCreateRequest
        {
            AgreementAccepted = false,
            AgreementVersion = GuestService.AgreementVersion
        }, default));
        await Assert.ThrowsAsync<GuestRequestException>(() => service.CreateAsync(new GuestCreateRequest
        {
            AgreementAccepted = true,
            AgreementVersion = "outdated"
        }, default));
        Assert.Empty(await db.GuestAccounts.ToArrayAsync());
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("expired")]
    [InlineData("revoked")]
    public async Task RejectsInactiveSessions(string mode)
    {
        var session = await service.CreateAsync(Agreement(), default);
        if (mode == "expired") clock.Utc = clock.Utc.AddDays(31);
        if (mode == "revoked") await service.RevokeAsync(session.SessionToken, default);
        var token = mode == "invalid" ? "guest." + new string('F', 64) : session.SessionToken;
        Assert.Equal(401, (await Assert.ThrowsAsync<GuestRequestException>(() => service.RestoreAsync(token, default))).Status);
        Assert.Equal(401, (await Assert.ThrowsAsync<GuestRequestException>(() => Accept(token, "attempt"))).Status);
    }

    [Fact]
    public async Task QuotaIsSharedAcrossFeaturesAndRetriesRemainIdempotentAfterExhaustion()
    {
        var session = await service.CreateAsync(Agreement(), default);
        for (var i = 1; i <= 3; i++)
        {
            var result = await Accept(session.SessionToken, $"request-{i}", feature: $"feature-{i}");
            Assert.Equal(i, result.Usage.Used);
            Assert.Equal(3 - i, result.Usage.Remaining);
        }
        Assert.Equal(403, (await Assert.ThrowsAsync<GuestRequestException>(() => Accept(session.SessionToken, "fourth"))).Status);
        var replay = await Accept(session.SessionToken, "request-1", feature: "feature-1");
        Assert.True(replay.Replayed);
        Assert.True(replay.Usage.RegistrationRequired);
        Assert.Equal(3, await db.GuestRequestUsage.CountAsync());
        Assert.Equal(409, (await Assert.ThrowsAsync<GuestRequestException>(() => Accept(session.SessionToken, "request-1", feature: "other"))).Status);
    }

    [Theory]
    [InlineData(GuestRequestKind.Sos)]
    [InlineData(GuestRequestKind.EssentialHumanitarian)]
    public async Task EmergencyAndHumanitarianRequestsRemainAcceptedAfterQuota(GuestRequestKind kind)
    {
        var session = await service.CreateAsync(Agreement(), default);
        for (var i = 0; i < 3; i++) await Accept(session.SessionToken, i.ToString());
        var result = await Accept(session.SessionToken, "emergency", kind);
        Assert.True(result.Accepted);
        Assert.Equal(3, result.Usage.Used);
        Assert.False((await db.GuestRequestUsage.SingleAsync(x => x.IdempotencyKey == "emergency")).CountsTowardQuota);
    }

    [Fact]
    public async Task GuestReliefIsOwnerScopedIdempotentAndQuotaExemptAfterLimit()
    {
        var session = await service.CreateAsync(Agreement(), default);
        for (var index = 0; index < GuestService.MaximumRequests; index++)
            await Accept(session.SessionToken, $"eligible-{index}");

        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("guest_id", session.GuestId.ToString())],
            GuestAuthenticationHandler.SchemeName));
        http.Request.Headers.Authorization = $"Guest {session.SessionToken}";
        http.Request.Headers["Idempotency-Key"] = "essential-water-request-1";

        var controller = new ReliefController(
            db,
            new ReliefWorkflowService(),
            new ReliefRequestService(),
            service)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        var dto = new ReliefRequestCreateDto
        {
            AffectedPersonCount = 4,
            Urgency = ReliefUrgency.High,
            LocationDescription = "Test location",
            Items =
            [
                new ReliefItemDto("Drinking Water", "Water bottles", "bottle", 12)
            ]
        };

        var created = Assert.IsType<CreatedAtActionResult>(
            await controller.Create(dto, default));
        var response = Assert.IsType<ReliefRequestUserResponseDto>(created.Value);
        Assert.Null(response.OwnerId);
        Assert.Single(response.Items);

        var replay = Assert.IsType<OkObjectResult>(
            await controller.Create(dto, default));
        Assert.IsType<ReliefRequestUserResponseDto>(replay.Value);
        Assert.Equal(1, await db.ReliefRequests.CountAsync(x => x.OwnerGuestId == session.GuestId));
        Assert.Equal(GuestService.MaximumRequests,
            await db.GuestAccounts.Where(x => x.GuestId == session.GuestId)
                .Select(x => x.UsedRequests).SingleAsync());
        var usage = await db.GuestRequestUsage.SingleAsync(
            x => x.GuestId == session.GuestId && x.IdempotencyKey == "essential-water-request-1");
        Assert.False(usage.CountsTowardQuota);

        var owned = Assert.IsType<OkObjectResult>(
            await controller.GetMineById(response.Id, default));
        Assert.IsType<ReliefRequestUserResponseDto>(owned.Value);
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("guest_id", Guid.NewGuid().ToString())],
            GuestAuthenticationHandler.SchemeName));
        Assert.IsType<ForbidResult>(await controller.GetMineById(response.Id, default));
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("guest_id", session.GuestId.ToString())],
            GuestAuthenticationHandler.SchemeName));

        http.Request.Headers["Idempotency-Key"] = "non-essential-relief";
        var nonEssential = new ReliefRequestCreateDto
        {
            AffectedPersonCount = 1,
            Urgency = ReliefUrgency.Normal,
            LocationDescription = "Test location",
            Items = [new ReliefItemDto("Medical Supplies", "Bandages", "pack", 1)]
        };
        var forbidden = Assert.IsType<ObjectResult>(
            await controller.Create(nonEssential, default));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Equal(1, await db.ReliefRequests.CountAsync(x => x.OwnerGuestId == session.GuestId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedAcceptanceRollsBackBothFeatureWritesAndQuota(bool throws)
    {
        var session = await service.CreateAsync(Agreement(), default);
        async Task<GuestAcceptance> Reject(AranDbContext context, CancellationToken ct)
        {
            context.GuestLocations.Add(new() { LocationId = Guid.NewGuid(), GuestId = session.GuestId, RequestReference = Guid.NewGuid(), CapturedAtUtc = clock.Utc.UtcDateTime, ReceivedAtUtc = clock.Utc.UtcDateTime });
            await context.SaveChangesAsync(ct);
            if (throws) throw new InvalidOperationException("feature rejected");
            return new(false, null);
        }
        var operation = () => service.AcceptAsync(session.SessionToken, "failed", "test", Fingerprint, GuestRequestKind.EligibleNonEmergency, Reject, default);
        if (throws) await Assert.ThrowsAsync<InvalidOperationException>(operation);
        else Assert.False((await operation()).Accepted);
        Assert.Empty(await db.GuestLocations.ToArrayAsync());
        Assert.Empty(await db.GuestRequestUsage.ToArrayAsync());
        Assert.Equal(0, (await service.RestoreAsync(session.SessionToken, default)).Usage.Used);
    }

    [Fact]
    public async Task ConcurrentIndependentContextsAcceptExactlyThreeRequests()
    {
        var session = await service.CreateAsync(Agreement(), default);
        using var start = new ManualResetEventSlim();
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(async () => {
            using var c = new SqliteConnection(connection.ConnectionString);
            c.Open(); SqliteTestCompatibility.Register(c);
            await using var context = Context(c);
            var guests = new GuestService(context, clock);
            start.Wait();
            try
            {
                return (await guests.AcceptAsync(session.SessionToken, i.ToString(), "test", Fingerprint,
                    GuestRequestKind.EligibleNonEmergency, (_, _) => Task.FromResult(new GuestAcceptance(true, i.ToString())), default)).Accepted;
            }
            catch (GuestRequestException ex) { Assert.Equal(403, ex.Status); return false; }
        })).ToArray();
        start.Set();
        Assert.Equal(3, (await Task.WhenAll(tasks)).Count(x => x));
        Assert.Equal(3, await db.GuestRequestUsage.CountAsync());
        Assert.Equal(3, (await service.RestoreAsync(session.SessionToken, default)).Usage.Used);
    }

    [Fact]
    public async Task ConcurrentRetriesWriteOneAcceptedRequest()
    {
        var session = await service.CreateAsync(Agreement(), default);
        var calls = 0;
        using var start = new ManualResetEventSlim();
        var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(async () => {
            using var c = new SqliteConnection(connection.ConnectionString);
            c.Open(); SqliteTestCompatibility.Register(c);
            await using var context = Context(c);
            start.Wait();
            return await new GuestService(context, clock).AcceptAsync(session.SessionToken, "same", "test", Fingerprint,
                GuestRequestKind.EligibleNonEmergency, (_, _) => {
                    Interlocked.Increment(ref calls);
                    return Task.FromResult(new GuestAcceptance(true, "accepted"));
                }, default);
        })).ToArray();
        start.Set();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, calls);
        Assert.Equal(3, results.Count(x => x.Replayed));
        Assert.Single(await db.GuestRequestUsage.ToArrayAsync());
        Assert.Equal(1, (await service.RestoreAsync(session.SessionToken, default)).Usage.Used);
    }

    private GuestLocationRequest Location(Guid? reference = null) => new() { RequestReference = reference ?? Guid.NewGuid(), Latitude = 6.9271, Longitude = 79.8612, AccuracyMeters = 12, CapturedAt = clock.Utc };

    [Fact]
    public async Task LocationOwnershipComesFromSessionAndDoesNotConsumeQuota()
    {
        var first = await service.CreateAsync(Agreement(), default);
        var other = await service.CreateAsync(Agreement(), default);
        var reference = Guid.NewGuid();
        var result = await service.SaveLocationAsync(first.SessionToken, Location(reference), default);
        var retry = await service.SaveLocationAsync(first.SessionToken, Location(reference), default);
        await service.SaveLocationAsync(other.SessionToken, Location(reference), default);
        Assert.Equal(result.LocationId, retry.LocationId);
        Assert.Equal(first.GuestId, (await db.GuestLocations.FindAsync(result.LocationId))!.GuestId);
        Assert.Equal(2, await db.GuestLocations.CountAsync());
        Assert.Equal(0, (await service.RestoreAsync(first.SessionToken, default)).Usage.Used);
        Assert.Equal(clock.Utc.UtcDateTime, result.ReceivedAtUtc);
    }

    [Theory]
    [InlineData(91, 0, 1, 0)]
    [InlineData(0, -181, 1, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 1, -25)]
    [InlineData(0, 0, 1, 1)]
    [InlineData(double.NaN, 0, 1, 0)]
    public async Task RejectsInvalidLocations(double lat, double lon, double accuracy, int hours)
    {
        var session = await service.CreateAsync(Agreement(), default);
        var request = new GuestLocationRequest { RequestReference = Guid.NewGuid(), Latitude = lat, Longitude = lon, AccuracyMeters = accuracy, CapturedAt = clock.Utc.AddHours(hours) };
        Assert.Equal(400, (await Assert.ThrowsAsync<GuestRequestException>(() => service.SaveLocationAsync(session.SessionToken, request, default))).Status);
        Assert.Empty(await db.GuestLocations.ToArrayAsync());
    }

    private async Task<(ClaimsPrincipal Principal, MobileSessionService Mobile, Guid UserId)> Registered(bool verified = true, string status = "active")
    {
        var user = new User { UserId = Guid.NewGuid(), LoginIdentifier = "guest-convert@example.test", NormalizedLoginIdentifier = "guest-convert@example.test", AccountStatus = status };
        user.UserRoles.Add(new() { User = user, Role = new() { RoleCode = "normal_user", Scope = "shared" } });
        db.Users.Add(user);
        var sessionId = Guid.NewGuid();
        db.MobileSessions.Add(new() { SessionId = sessionId, UserId = user.UserId, CreatedAtUtc = clock.Utc.UtcDateTime, ExpiresAtUtc = clock.Utc.UtcDateTime.AddDays(1) });
        if (verified) db.RegistrationOtpChallenges.Add(new() { UserId = user.UserId, OtpHash = new byte[32], CreatedAt = clock.Utc, SentAt = clock.Utc, ExpiresAt = clock.Utc.AddMinutes(5), ConsumedAt = clock.Utc });
        await db.SaveChangesAsync();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", user.UserId.ToString()), new Claim("msid", sessionId.ToString()), new Claim("role", "normal_user") }, "Bearer"));
        var jwt = new JwtTokenService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests", ["Jwt:SigningKey"] = Convert.ToBase64String(new byte[32]) }).Build(), clock);
        return (principal, new(db, jwt, clock), user.UserId);
    }

    [Fact]
    public async Task ConversionLinksHistoryWithoutChangingRolesAndRevokesAllGuestSessions()
    {
        var session = await service.CreateAsync(Agreement(), default);
        await Accept(session.SessionToken, "history");
        await service.SaveLocationAsync(session.SessionToken, Location(), default);
        var registered = await Registered();
        var result = await service.ConvertAsync(session.SessionToken, registered.Principal, registered.Mobile, default);
        Assert.Equal(registered.UserId, result.UserId);
        var guest = await db.GuestAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(registered.UserId, guest.ConvertedUserId);
        Assert.Equal(1, guest.UsedRequests);
        Assert.Single(await db.GuestRequestUsage.ToArrayAsync());
        Assert.Single(await db.GuestLocations.ToArrayAsync());
        Assert.All(await db.GuestSessions.AsNoTracking().ToArrayAsync(), x => Assert.NotNull(x.RevokedAtUtc));
        Assert.Equal("normal_user", (await db.UserRoles.Include(x => x.Role).SingleAsync()).Role.RoleCode);
        Assert.Empty(await db.Bookings.ToArrayAsync());
        await Assert.ThrowsAsync<GuestRequestException>(() => service.RestoreAsync(session.SessionToken, default));
        await Assert.ThrowsAsync<GuestRequestException>(() => service.ConvertAsync(session.SessionToken, registered.Principal, registered.Mobile, default));
    }

    [Theory]
    [InlineData("anonymous", 401)]
    [InlineData("unverified", 403)]
    [InlineData("inactive", 401)]
    [InlineData("revoked", 401)]
    [InlineData("guest", 401)]
    public async Task ConversionRejectsUnauthorizedAccounts(string mode, int status)
    {
        var session = await service.CreateAsync(Agreement(), default);
        var registered = await Registered(mode != "unverified", mode == "inactive" ? "inactive" : "active");
        var principal = registered.Principal;
        if (mode == "anonymous") principal = new();
        if (mode == "guest") principal = new(new ClaimsIdentity([new Claim("guest_id", session.GuestId.ToString())], "Guest"));
        if (mode == "revoked") await db.MobileSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, clock.Utc.UtcDateTime));
        Assert.Equal(status, (await Assert.ThrowsAsync<GuestRequestException>(() => service.ConvertAsync(session.SessionToken, principal, registered.Mobile, default))).Status);
        Assert.Null((await db.GuestAccounts.AsNoTracking().SingleAsync()).ConvertedUserId);
        Assert.Equal(session.GuestId, (await service.RestoreAsync(session.SessionToken, default)).GuestId);
    }

    [Fact]
    public async Task GuestSchemeCannotAuthenticateRegisteredOrPrivilegedRoutes()
    {
        var session = await service.CreateAsync(Agreement(), default);
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services => {
            services.AddRouting(); services.AddLogging(); services.AddSingleton(service);
            services.AddAuthentication("Bearer").AddJwtBearer("Bearer", _ => { })
                .AddScheme<AuthenticationSchemeOptions, GuestAuthenticationHandler>("Guest", _ => { });
            services.AddAuthorization();
        }).Configure(app => {
            app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
            app.UseEndpoints(endpoints => {
                endpoints.MapGet("/guest", (ClaimsPrincipal user) => new { id = user.FindFirst("guest_id")!.Value, roles = user.FindAll("role").Count() })
                    .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = "Guest" });
                endpoints.MapGet("/registered", () => "private").RequireAuthorization();
                foreach (var role in new[] { "admin", "service_provider", "normal_user" })
                    endpoints.MapGet("/" + role, () => "private").RequireAuthorization(p => p.AddAuthenticationSchemes("Guest").RequireRole(role));
            });
        })).StartAsync();
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Guest", session.SessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/guest")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/registered")).StatusCode);
        foreach (var role in new[] { "admin", "service_provider", "normal_user" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/" + role)).StatusCode);
        await service.RevokeAsync(session.SessionToken, default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/guest")).StatusCode);
    }

    [Fact]
    public async Task GuestHttpEndpointsValidateOwnershipAndRejectGuestConversion()
    {
        var registered = await Registered();
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services => {
            services.AddControllers().AddApplicationPart(typeof(GuestsController).Assembly);
            services.AddSingleton(service); services.AddSingleton(registered.Mobile);
            services.AddAuthentication("Bearer").AddJwtBearer("Bearer", _ => { })
                .AddScheme<AuthenticationSchemeOptions, GuestAuthenticationHandler>("Guest", _ => { });
            services.AddAuthorization();
            services.AddRateLimiter(options => options.AddPolicy("registration", _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("test")));
        }).Configure(app => {
            app.UseRouting(); app.UseRateLimiter(); app.UseAuthentication(); app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();
        var client = host.GetTestClient();
        var response = await client.PostAsJsonAsync("/api/guests/session", new GuestCreateRequest
        {
            AgreementAccepted = true,
            AgreementVersion = GuestService.AgreementVersion
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var session = (await response.Content.ReadFromJsonAsync<GuestSessionResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Guest", session.SessionToken);
        Assert.Equal(session.GuestId, (await client.GetFromJsonAsync<GuestMeResponse>("/api/guests/me"))!.GuestId);
        Assert.Equal(3, (await client.GetFromJsonAsync<GuestUsageResponse>("/api/guests/usage"))!.Remaining);
        var reference = Guid.NewGuid();
        response = await client.PostAsJsonAsync("/api/guests/location", new { guestId = Guid.NewGuid(), requestReference = reference, latitude = 6d, longitude = 80d, accuracyMeters = 1d, capturedAt = clock.Utc });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(session.GuestId, (await db.GuestLocations.SingleAsync()).GuestId);
        response = await client.PostAsJsonAsync("/api/guests/location", new { requestReference = reference });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType!.ToString());
        response = await client.PostAsJsonAsync("/api/guests/convert", new { guestToken = session.SessionToken });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        response = await client.GetAsync("/api/nearfix/jobs");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/api/guests/usage", null)).StatusCode);
    }

    public void Dispose() { db.Dispose(); connection.Dispose(); }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}

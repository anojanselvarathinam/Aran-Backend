using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.DTOs;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.DTOs;
using Aran.Api.Services;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class NearFixBookingHttpTests : IDisposable
{
    private readonly string _database = $"Data Source=booking-http-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    private readonly SqliteConnection _anchor;
    private readonly IHost _host;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly Guid _customer = Guid.NewGuid(), _other = Guid.NewGuid(), _providerUser = Guid.NewGuid();
    private readonly Guid _provider = Guid.NewGuid(), _service = Guid.NewGuid();
    private readonly Guid _labourPriceVersion = Guid.NewGuid();

    public NearFixBookingHttpTests()
    {
        _anchor = Open();
        using (var db = Db())
        {
            db.Database.EnsureCreated();
            var customerRole = Guid.NewGuid(); var providerRole = Guid.NewGuid(); var category = Guid.NewGuid();
            db.Roles.AddRange(new Role { RoleId = customerRole, RoleCode = "normal_user", Scope = "shared" },
                new Role { RoleId = providerRole, RoleCode = "service_provider", Scope = "nearfix" });
            foreach (var id in new[] { _customer, _other, _providerUser })
                db.Users.Add(new User { UserId = id, LoginIdentifier = $"{id}@example.test",
                    NormalizedLoginIdentifier = $"{id}@example.test", AccountStatus = "active" });
            db.UserRoles.AddRange(new UserRole { UserId = _customer, RoleId = customerRole },
                new UserRole { UserId = _other, RoleId = customerRole },
                new UserRole { UserId = _providerUser, RoleId = providerRole });
            db.Providers.Add(new Provider { ProviderId = _provider, UserId = _providerUser, DisplayName = "Provider",
                Latitude = 0, Longitude = 0, ServiceRadiusKm = 30,
                VerificationStatus = ProviderVerificationStatus.Verified, IsAvailable = true });
            db.ServiceCategories.Add(new ServiceCategory { CategoryId = category, Name = "Cleaning", IsActive = true });
            db.Services.Add(new ServiceCatalogEntry { ServiceId = _service, CategoryId = category, Name = "Home cleaning",
                IsActive = true, FixedLabourChargeLkr = 5000m, LabourPriceVersionId = _labourPriceVersion });
            db.ServiceLabourChargeVersions.Add(new ServiceLabourChargeVersion { VersionId = _labourPriceVersion,
                ServiceId = _service, AmountLkr = 5000m, ChangedByAdminUserId = Guid.NewGuid(),
                EffectiveAtUtc = DateTime.UtcNow.AddDays(-1) });
            db.ProviderServices.Add(new ProviderServiceRegistration { ProviderId = _provider, ServiceId = _service, IsActive = true });
            db.SaveChanges();
        }
        _host = new HostBuilder().UseEnvironment(Environments.Development).ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddScoped(_ => Open());
                services.AddDbContext<AranDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<SqliteConnection>())
                    .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
                services.AddHttpContextAccessor();
                services.AddScoped<ProviderAvailabilityStore>();
                services.AddScoped<IProviderJobState, BookingJobState>();
                services.AddScoped<BookingService>();
                services.AddScoped<JobLifecycle>();
                services.AddScoped<IJobService, JobService>();
                services.AddScoped<NotificationService>();
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                        ValidateIssuer = true, ValidIssuer = "booking-tests",
                        ValidateAudience = true, ValidAudience = "booking-tests",
                        ValidateLifetime = true, RequireSignedTokens = true, RequireExpirationTime = true,
                        ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero,
                        RoleClaimType = "role"
                    };
                });
                services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
                services.AddAuthorization(options =>
                {
                    options.AddPolicy("SharedNormalUser", policy => policy.RequireAuthenticatedUser()
                        .AddRequirements(new RoleScopeRequirement("normal_user", "shared")));
                    options.AddPolicy("NearFixServiceProvider", policy => policy.RequireAuthenticatedUser()
                        .AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));
                });
                services.AddControllers().AddApplicationPart(typeof(CustomerBookingsController).Assembly);
            }).Configure(app =>
            {
                app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
    }

    [Fact]
    public async Task ProtectedRoutesEnforceJwtPersistedRoleAndParticipantWithNoStore()
    {
        using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/nearfix/bookings")).StatusCode);
        using var provider = Client(_providerUser, "service_provider", "nearfix");
        Assert.Equal(HttpStatusCode.Forbidden, (await provider.GetAsync("/api/nearfix/bookings")).StatusCode);
        using var customer = Client(_customer, "normal_user", "shared");
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Fix sink",
            CustomerLatitude = 0, CustomerLongitude = 0, PreferredAtUtc = DateTime.UtcNow.AddHours(30),
            VisibleLabourChargeLkr = 5000m, LabourPriceVersionId = _labourPriceVersion
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains("no-store", created.Headers.CacheControl?.ToString());
        var booking = await created.Content.ReadFromJsonAsync<BookingResponse>();
        Assert.NotNull(booking);
        var own = await customer.GetAsync($"/api/nearfix/bookings/{booking.BookingId}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Contains("no-store", own.Headers.CacheControl?.ToString());
        using var other = Client(_other, "normal_user", "shared");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/nearfix/bookings/{booking.BookingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await provider.GetAsync($"/api/nearfix/provider/bookings/{booking.BookingId}")).StatusCode);
    }

    [Fact]
    public async Task ProviderCancellationRouteRequiresReasonAndReleasesJob()
    {
        using var customer = Client(_customer, "normal_user", "shared");
        using var provider = Client(_providerUser, "service_provider", "nearfix");
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", new BookingWriteRequest
        {
            ProviderId = _provider, ServiceId = _service, WorkDescription = "Fix sink",
            CustomerLatitude = 0, CustomerLongitude = 0,
            PreferredAtUtc = DateTime.UtcNow.AddHours(30), VisibleLabourChargeLkr = 5000m,
            LabourPriceVersionId = _labourPriceVersion
        });
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        var path = $"/api/nearfix/provider/bookings/{booking.BookingId}";
        Assert.Equal(HttpStatusCode.OK, (await provider.PatchAsync(path + "/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await provider.PatchAsJsonAsync(path + "/cancel",
            new BookingCancellationRequest())).StatusCode);
        var cancelled = await provider.PatchAsJsonAsync(path + "/cancel",
            new BookingCancellationRequest { Reason = "Cannot attend" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.False((await cancelled.Content.ReadFromJsonAsync<BookingResponse>())!.TransportChargeEligible);
        using var db = Db();
        Assert.Equal(JobStatuses.Cancelled, (await db.Jobs.SingleAsync()).Status);
        Assert.Equal(1, await db.Notifications.CountAsync(x => x.UserId == _providerUser
            && x.NotificationType == NotificationType.NearFixBookingRequested));
        Assert.Equal(1, await db.Notifications.CountAsync(x => x.UserId == _customer
            && x.NotificationType == NotificationType.NearFixBookingAccepted));
        Assert.Equal(1, await db.Notifications.CountAsync(x => x.UserId == _customer
            && x.NotificationType == NotificationType.NearFixBookingCancelled));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_database); connection.Open();
        SqliteTestCompatibility.Register(connection); return connection;
    }
    private AranDbContext Db() => new(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_anchor)
        .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
    private HttpClient Client(Guid? id = null, string? role = null, string? scope = null)
    {
        var client = _host.GetTestClient();
        if (id is null) return client;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "booking-tests", Audience = "booking-tests", Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = id.ToString()!, ["role"] = new[] { role! },
                ["role_scopes"] = new[] { new Dictionary<string, string> { ["roleCode"] = role!, ["scope"] = scope! } } },
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
    public void Dispose() { _host.Dispose(); _anchor.Dispose(); }
}

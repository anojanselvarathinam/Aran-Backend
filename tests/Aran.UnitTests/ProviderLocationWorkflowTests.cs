using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

namespace Aran.UnitTests;

/// <summary>
/// The provider's registered district, from Flutter registration through Admin approval to the
/// provider's Service Area screen and customer discovery, over HTTP. The same scenarios run on
/// an in-memory SQLite database and, when <see cref="PostgresTestDatabase.Variable"/> names a
/// local PostgreSQL server, on a fresh PostgreSQL database built from the real migrations.
/// </summary>
public abstract class ProviderLocationWorkflowTestsBase : IDisposable
{
    private const string Issuer = "provider-location-tests";
    private const string Coverage = "/api/providers/me/service-coverage";
    private const string AdminApplications = "/api/admin/role-applications";
    private const string AngularPendingQueue = AdminApplications + "?roleCode=service_provider&status=Pending&page=1&pageSize=100";
    private const string AdminEmail = "admin@location-workflow.test";
    // District centres the backend registers (ProviderServiceAreaDefaults), and a town inside Badulla district.
    private static readonly (double Lat, double Lon) Badulla = (6.9934, 81.0550), Colombo = (6.9271, 79.8612),
        Bandarawela = (6.8290, 80.9870);

    private readonly DbContextOptions<AranDbContext> _options;
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly CapturingEmailSender _mail = new();
    private readonly IHost _host;
    private readonly Guid _admin, _vehicleService;
    private readonly CatalogService _battery, _minorRepair;

    /// <summary>A catalog service with its Admin-authorised labour price, as the app reads it.</summary>
    private sealed record CatalogService(Guid Id, decimal PriceLkr, Guid PriceVersionId);

    protected ProviderLocationWorkflowTestsBase(Action<DbContextOptionsBuilder, IServiceProvider?> useDatabase,
        Action<IServiceCollection>? addDatabaseServices = null)
    {
        var builder = new DbContextOptionsBuilder<AranDbContext>();
        useDatabase(builder, null);
        _options = builder.Options;
        (_admin, _vehicleService, _battery, _minorRepair) = Seed();

        _host = new HostBuilder().UseEnvironment(Environments.Development).ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                addDatabaseServices?.Invoke(services);
                services.AddDbContext<AranDbContext>((provider, options) => useDatabase(options, provider));
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddSingleton<IEmailSender>(_mail);
                services.AddSingleton<PasswordHashingService>();
                services.AddSingleton<IEmailOtpService>(new EmailOtpService(Options.Create(new OtpOptions
                    { HashingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })));
                services.AddScoped<IRegistrationService, RegistrationService>();
                services.AddRoleApplicationServices();
                services.AddProviderServices();
                services.AddServiceDiscoveryServices();
                services.RemoveAll<IHostedService>();
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                        ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = Issuer,
                        ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                        ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero, RoleClaimType = "role"
                    };
                });
                services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
                services.AddAuthorization(options =>
                {
                    options.AddPolicy("SharedAdmin", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("admin", "shared")));
                    options.AddPolicy("SharedNormalUser", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("normal_user", "shared")));
                    options.AddPolicy("NearFixServiceProvider", p => p.RequireAuthenticatedUser().AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));
                });
                services.AddControllers().AddApplicationPart(typeof(RoleApplicationsController).Assembly);
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).Start();
    }

    // Registered in Badulla: the provider's Service Area shows Badulla and customers find them
    // within their coverage of Badulla, and only there.
    protected async Task RegisteredDistrictBecomesTheProviderLocationAndDiscoveryCoverageScenario()
    {
        var userId = await RegisterAndApprove("rashini", "Rashini", "Badulla");
        await using (var db = Db())
        {
            var provider = await db.Providers.Include(x => x.Categories).SingleAsync(x => x.UserId == userId);
            Assert.Equal(Badulla.Lat, provider.Latitude!.Value, 6);
            Assert.Equal(Badulla.Lon, provider.Longitude!.Value, 6);
            Assert.Equal(30, provider.ServiceRadiusKm);
            Assert.Equal(_vehicleService, Assert.Single(provider.Categories).CategoryId);
        }

        using var app = ProviderApp(userId);
        var coverage = await app.GetAsync(Coverage);
        var coverageText = await coverage.Content.ReadAsStringAsync();
        var coverageJson = await ReadJson(coverage);
        Assert.Equal("Badulla", coverageJson.GetProperty("serviceArea").GetString());
        Assert.Equal(30, coverageJson.GetProperty("serviceRadiusKm").GetInt32());
        // The provider's own coordinates are never sent to the app.
        Assert.DoesNotContain("latitude", coverageText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", coverageText, StringComparison.OrdinalIgnoreCase);

        var providerId = await GoOnline(app, userId);
        var inBadulla = Assert.Single(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        Assert.Equal(0d, inBadulla.DistanceMeters);
        var inBandarawela = Assert.Single(await Discover("Vehicle Service", Bandarawela), x => x.Id == providerId);
        Assert.InRange(inBandarawela.DistanceMeters!.Value, 15_000d, 25_000d);
        Assert.DoesNotContain(await Discover("Vehicle Service", Colombo), x => x.Id == providerId);
        Assert.Contains(await Discover("Vehicle Service", null), x => x.Id == providerId);
        Assert.DoesNotContain(await Discover("Electrical", Badulla), x => x.Id == providerId);
    }

    // A provider whose district is wrong corrects it from the Service Area screen: no new
    // registration, no Admin action, and verification and activation are untouched.
    protected async Task ApprovedProviderCorrectsAWrongDistrictWithoutRegisteringAgainScenario()
    {
        var userId = await RegisterAndApprove("moved", "Moved Provider", "Colombo");
        using var app = ProviderApp(userId);
        var providerId = await GoOnline(app, userId);
        Assert.DoesNotContain(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        Assert.Contains(await Discover("Vehicle Service", Colombo), x => x.Id == providerId);

        foreach (var invalid in new object[]
                 {
                     new { serviceRadiusKm = 30, serviceArea = "Atlantis" },
                     new { serviceRadiusKm = 30, serviceArea = "" },
                     new { serviceRadiusKm = (int?)null, serviceArea = "Badulla" },
                 })
            Assert.Equal(HttpStatusCode.BadRequest, (await app.PutAsJsonAsync(Coverage, invalid)).StatusCode);
        using (var anonymous = _host.GetTestClient())
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await anonymous.PutAsJsonAsync(Coverage, new { serviceRadiusKm = 30, serviceArea = "Badulla" })).StatusCode);
        using (var customerOnly = Client(userId, ("normal_user", "shared")))
            Assert.Equal(HttpStatusCode.Forbidden,
                (await customerOnly.PutAsJsonAsync(Coverage, new { serviceRadiusKm = 30, serviceArea = "Badulla" })).StatusCode);
        Assert.Equal("Colombo", (await ReadJson(await app.GetAsync(Coverage))).GetProperty("serviceArea").GetString());

        var corrected = await ReadJson(await app.PutAsJsonAsync(Coverage, new { serviceRadiusKm = 25, serviceArea = " badulla " }));
        Assert.Equal("Badulla", corrected.GetProperty("serviceArea").GetString());
        Assert.Equal(25, corrected.GetProperty("serviceRadiusKm").GetInt32());
        Assert.Equal(providerId, corrected.GetProperty("providerId").GetGuid());
        var reread = await ReadJson(await app.GetAsync(Coverage));
        Assert.Equal("Badulla", reread.GetProperty("serviceArea").GetString());
        Assert.Equal(25, reread.GetProperty("serviceRadiusKm").GetInt32());
        await using (var db = Db())
        {
            var provider = await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == providerId);
            Assert.Equal(Badulla.Lat, provider.Latitude!.Value, 6);
            Assert.Equal(Badulla.Lon, provider.Longitude!.Value, 6);
            Assert.Equal(ProviderVerificationStatus.Verified, provider.VerificationStatus);
            Assert.True(provider.IsActive);
            Assert.Single(await db.RoleApplications.Where(x => x.UserId == userId).ToListAsync());
        }
        Assert.Contains(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        Assert.DoesNotContain(await Discover("Vehicle Service", Colombo), x => x.Id == providerId);

        // Saving only the radius, as the Service Area screen does when the district is unchanged, keeps it.
        Assert.Equal("Badulla", (await ReadJson(await app.PutAsJsonAsync(Coverage, new { serviceRadiusKm = 30 })))
            .GetProperty("serviceArea").GetString());
    }

    // A provider approved before the registered district was stored on the provider has no centre.
    // Without re-registering and without any record being rewritten, they are found, shown and
    // booked in the district of their approved application, with the default radius, and nowhere else.
    protected async Task OlderApprovalWithoutACentreIsFoundAndBookedInItsApplicationDistrictScenario()
    {
        var userId = await RegisterAndApprove("legacy", "Legacy Provider", "Badulla");
        using var app = ProviderApp(userId);
        var providerId = await GoOnline(app, userId);
        await using (var db = Db())
            await db.Providers.Where(x => x.ProviderId == providerId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Latitude, (double?)null).SetProperty(x => x.Longitude, (double?)null)
                .SetProperty(x => x.ServiceRadiusKm, (int?)null));

        Assert.Contains(await Discover("Vehicle Service", null), x => x.Id == providerId);
        var found = Assert.Single(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        Assert.Equal(0, found.DistanceMeters);
        Assert.DoesNotContain(await Discover("Vehicle Service", Colombo), x => x.Id == providerId);

        using var anonymous = _host.GetTestClient();
        Assert.Equal("Badulla", (await ReadJson(await anonymous.GetAsync($"/api/providers/{providerId}")))
            .GetProperty("serviceArea").GetString());
        var coverage = await ReadJson(await app.GetAsync(Coverage));
        Assert.Equal("Badulla", coverage.GetProperty("serviceArea").GetString());
        Assert.Equal(30, coverage.GetProperty("serviceRadiusKm").GetInt32());

        // A customer in Badulla books the service the provider chose; it reaches the provider.
        Assert.Equal(HttpStatusCode.Created,
            (await app.PostAsJsonAsync("/api/providers/me/services", new { serviceId = _battery.Id })).StatusCode);
        using var customer = Client(await RegisterCustomer(), ("normal_user", "shared"));
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", BookingBody(providerId, _battery));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await ReadJson(created)).GetProperty("bookingId").GetGuid();
        Assert.Contains((await ReadJson(await app.GetAsync("/api/nearfix/provider/bookings"))).GetProperty("items")
            .EnumerateArray(), x => x.GetProperty("bookingId").GetGuid() == bookingId);

        // Nothing was written to the provider: the centre is only read from the application.
        await using (var db = Db())
        {
            var stored = await db.Providers.AsNoTracking().SingleAsync(x => x.ProviderId == providerId);
            Assert.Null(stored.Latitude);
            Assert.Null(stored.Longitude);
            Assert.Null(stored.ServiceRadiusKm);
        }

        // Choosing a district explicitly still works and then wins.
        Assert.Equal("Colombo", (await ReadJson(await app.PutAsJsonAsync(Coverage, new { serviceRadiusKm = 30, serviceArea = "Colombo" })))
            .GetProperty("serviceArea").GetString());
        Assert.Contains(await Discover("Vehicle Service", Colombo), x => x.Id == providerId);
        Assert.DoesNotContain(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
    }

    // A provider with neither a stored centre nor a district on their approved application cannot be
    // placed: they stay browsable but are not listed for, or bookable at, any customer location.
    protected async Task ProviderWithoutAnyRegisteredDistrictIsNotListedByLocationScenario()
    {
        var userId = await RegisterAndApprove("nodistrict", "No District Provider", "Badulla");
        using var app = ProviderApp(userId);
        var providerId = await GoOnline(app, userId);
        await using (var db = Db())
        {
            await db.Providers.Where(x => x.ProviderId == providerId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Latitude, (double?)null).SetProperty(x => x.Longitude, (double?)null)
                .SetProperty(x => x.ServiceRadiusKm, (int?)null));
            await db.RoleApplications.Where(x => x.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ServiceArea, (string?)null));
        }

        Assert.Contains(await Discover("Vehicle Service", null), x => x.Id == providerId);
        Assert.DoesNotContain(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        Assert.Equal(JsonValueKind.Null, (await ReadJson(await app.GetAsync(Coverage)))
            .GetProperty("serviceArea").ValueKind);

        Assert.Equal(HttpStatusCode.Created,
            (await app.PostAsJsonAsync("/api/providers/me/services", new { serviceId = _battery.Id })).StatusCode);
        using var customer = Client(await RegisterCustomer(), ("normal_user", "shared"));
        Assert.Equal(HttpStatusCode.Conflict,
            (await customer.PostAsJsonAsync("/api/nearfix/bookings", BookingBody(providerId, _battery))).StatusCode);
    }

    // An approved provider picks the services they offer under their approved category; customers see
    // exactly those services and the provider's district on the public profile, book one, and the
    // request reaches the provider's dashboard. No service is assigned without the provider's choice.
    protected async Task ApprovedProviderChoosesServicesAndReceivesACustomerBookingScenario()
    {
        var userId = await RegisterAndApprove("booked", "Booked Provider", "Badulla");
        using var app = ProviderApp(userId);
        var providerId = await GoOnline(app, userId);
        using var anonymous = _host.GetTestClient();
        var offeredByProvider = $"/api/providers/{providerId}/services";

        // Until the provider chooses, customers see every bookable service of the approved category,
        // but nothing is registered on the provider's behalf.
        Assert.Equal(new[] { _battery.Id, _minorRepair.Id }, (await ReadJson(await anonymous.GetAsync(offeredByProvider)))
            .EnumerateArray().Select(x => x.GetProperty("serviceId").GetGuid()));
        Assert.Empty((await ReadJson(await app.GetAsync("/api/providers/me/services"))).EnumerateArray());

        // The customer-facing profile shows the registered district, never coordinates.
        var profile = await anonymous.GetAsync($"/api/providers/{providerId}");
        var profileText = await profile.Content.ReadAsStringAsync();
        Assert.Equal("Badulla", (await ReadJson(profile)).GetProperty("serviceArea").GetString());
        Assert.DoesNotContain("latitude", profileText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", profileText, StringComparison.OrdinalIgnoreCase);

        // My Services lists the catalog of the provider's approved category, as the app requests it.
        var catalog = (await ReadJson(await anonymous.GetAsync(
                $"/api/services?categoryId={_vehicleService}&page=1&pageSize=100")))
            .EnumerateArray().Select(x => x.GetProperty("serviceId").GetGuid()).ToArray();
        Assert.Contains(_battery.Id, catalog);
        Assert.Contains(_minorRepair.Id, catalog);

        // The provider saves only the service they offer, by its catalog service ID.
        Assert.Equal(HttpStatusCode.Created,
            (await app.PostAsJsonAsync("/api/providers/me/services", new { serviceId = _battery.Id })).StatusCode);
        var offered = (await ReadJson(await anonymous.GetAsync(offeredByProvider))).EnumerateArray().ToArray();
        Assert.Equal(_battery.Id, Assert.Single(offered).GetProperty("serviceId").GetGuid());
        Assert.Equal(_battery.Id, Assert.Single((await ReadJson(await app.GetAsync("/api/providers/me/services")))
            .EnumerateArray()).GetProperty("serviceId").GetGuid());
        Assert.Equal("Battery replacement", offered[0].GetProperty("name").GetString());
        Assert.Equal(_battery.PriceVersionId, offered[0].GetProperty("labourPriceVersionId").GetGuid());

        // A customer in Badulla finds the provider; a service the provider did not choose cannot be booked.
        Assert.Contains(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        using var customer = Client(await RegisterCustomer(), ("normal_user", "shared"));
        var notOffered = await customer.PostAsJsonAsync("/api/nearfix/bookings", BookingBody(providerId, _minorRepair));
        Assert.False(notOffered.IsSuccessStatusCode, await notOffered.Content.ReadAsStringAsync());

        // Booking the chosen service, with the body the Flutter booking confirmation sends.
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", BookingBody(providerId, _battery));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = await ReadJson(created);
        var bookingId = booking.GetProperty("bookingId").GetGuid();
        Assert.Equal("Pending", booking.GetProperty("status").GetString());
        Assert.Equal(_battery.Id, booking.GetProperty("serviceId").GetGuid());

        // The request reaches the provider: New Requests list and the dashboard's pending count.
        var requests = (await ReadJson(await app.GetAsync("/api/nearfix/provider/bookings"))).GetProperty("items")
            .EnumerateArray().ToArray();
        var request = Assert.Single(requests, x => x.GetProperty("bookingId").GetGuid() == bookingId);
        Assert.Equal("Pending", request.GetProperty("status").GetString());
        Assert.Equal("Battery replacement", request.GetProperty("serviceName").GetString());
        Assert.Equal(1, (await ReadJson(await app.GetAsync("/api/nearfix/provider/bookings/dashboard")))
            .GetProperty("pending").GetInt32());
    }

    // An approved provider who goes online but never opens My Services can still be booked for any
    // bookable service of their approved category; nothing is registered for them in the database.
    protected async Task OnlineProviderWithoutChosenServicesIsBookableForTheirCategoryScenario()
    {
        var userId = await RegisterAndApprove("unchosen", "Unchosen Provider", "Badulla");
        using var app = ProviderApp(userId);
        var providerId = await GoOnline(app, userId);

        Assert.Contains(await Discover("Vehicle Service", Badulla), x => x.Id == providerId);
        using var customer = Client(await RegisterCustomer(), ("normal_user", "shared"));
        var created = await customer.PostAsJsonAsync("/api/nearfix/bookings", BookingBody(providerId, _minorRepair));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await ReadJson(created)).GetProperty("bookingId").GetGuid();
        Assert.Contains((await ReadJson(await app.GetAsync("/api/nearfix/provider/bookings"))).GetProperty("items")
            .EnumerateArray(), x => x.GetProperty("bookingId").GetGuid() == bookingId);

        await using var db = Db();
        Assert.False(await db.ProviderServices.AnyAsync(x => x.ProviderId == providerId));
    }

    private static object BookingBody(Guid providerId, CatalogService service) => new
    {
        providerId, serviceId = service.Id, workDescription = "The car battery does not hold its charge.",
        customerLatitude = Badulla.Lat, customerLongitude = Badulla.Lon,
        preferredAtUtc = DateTime.UtcNow.AddHours(30), visibleLabourChargeLkr = service.PriceLkr,
        labourPriceVersionId = service.PriceVersionId
    };

    // A customer registers in the app exactly as a provider does, without provider details.
    private async Task<Guid> RegisterCustomer()
    {
        var email = $"customer.{Guid.NewGuid():N}@location-workflow.test";
        using var anonymous = _host.GetTestClient();
        Assert.Equal(HttpStatusCode.Created, (await anonymous.PostAsJsonAsync("/api/auth/register", new
        {
            email, password = "ValidPassword123!", displayName = "Badulla Customer", role = "normal_user",
            mobileNumber = "0771234567", acceptTerms = true, acceptPrivacy = true
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await anonymous.PostAsJsonAsync("/api/auth/register/verify-otp", new { email, otp = _mail.CodeFor(email) })).StatusCode);
        await using var db = Db();
        return await db.Users.Where(x => x.NormalizedLoginIdentifier == email).Select(x => x.UserId).SingleAsync();
    }

    private async Task<Guid> RegisterAndApprove(string name, string displayName, string district)
    {
        var email = $"{name}.{Guid.NewGuid():N}@location-workflow.test";
        using var anonymous = _host.GetTestClient();
        // The body the Flutter CreateAccountScreen sends for a Vehicle Service provider.
        var registered = await anonymous.PostAsJsonAsync("/api/auth/register", new
        {
            email, password = "ValidPassword123!", displayName, role = "normal_user",
            mobileNumber = "0771234567", acceptTerms = true, acceptPrivacy = true,
            providerSpecialization = "vehicle_service", providerExperienceYears = 1,
            providerServiceArea = district, providerDescription = "Vehicle servicing and repairs"
        });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await anonymous.PostAsJsonAsync("/api/auth/register/verify-otp", new { email, otp = _mail.CodeFor(email) })).StatusCode);
        Guid userId;
        await using (var db = Db())
            userId = await db.Users.Where(x => x.NormalizedLoginIdentifier == email).Select(x => x.UserId).SingleAsync();

        using var admin = Client(_admin, ("admin", "shared"));
        var item = (await ReadJson(await admin.GetAsync(AngularPendingQueue))).GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("userId").GetString() == userId.ToString());
        Assert.Equal(district, item.GetProperty("serviceArea").GetString());
        var applicationId = item.GetProperty("applicationId").GetString();
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PatchAsync($"{AdminApplications}/{applicationId}/approve", JsonContent.Create(new { }))).StatusCode);
        return userId;
    }

    private async Task<Guid> GoOnline(HttpClient app, Guid userId)
    {
        Assert.Equal(HttpStatusCode.OK, (await app.PutAsJsonAsync("/api/providers/me/availability", new { status = "Available" })).StatusCode);
        await using var db = Db();
        return await db.Providers.Where(x => x.UserId == userId).Select(x => x.ProviderId).SingleAsync();
    }

    // Exactly what the Flutter Top Professionals screen sends: the category name as keyword and
    // the customer's confirmed location, without a search radius.
    private async Task<(Guid Id, double? DistanceMeters)[]> Discover(string category, (double Lat, double Lon)? at)
    {
        var query = $"/api/service-discovery/search?keyword={Uri.EscapeDataString(category)}";
        if (at is { } point)
            query += string.Create(CultureInfo.InvariantCulture, $"&latitude={point.Lat}&longitude={point.Lon}");
        return (await ReadJson(await _host.GetTestClient().GetAsync(query))).EnumerateArray()
            .Select(x => (Guid.Parse(x.GetProperty("providerId").GetString()!),
                x.GetProperty("approximateDistanceMeters").ValueKind == JsonValueKind.Number
                    ? x.GetProperty("approximateDistanceMeters").GetDouble() : (double?)null))
            .ToArray();
    }

    private (Guid Admin, Guid VehicleService, CatalogService Battery, CatalogService MinorRepair) Seed()
    {
        using var db = Db();
        Guid RoleId(string code, string scope)
        {
            var existing = db.Roles.SingleOrDefault(x => x.RoleCode == code && x.Scope == scope);
            if (existing is not null) return existing.RoleId;
            var role = new Role { RoleId = Guid.NewGuid(), RoleCode = code, Scope = scope };
            db.Roles.Add(role);
            db.SaveChanges();
            return role.RoleId;
        }
        var adminRole = RoleId("admin", "shared");
        RoleId("normal_user", "shared");
        RoleId("service_provider", "nearfix");
        Guid Category(string name)
        {
            var existing = db.ServiceCategories.AsEnumerable().SingleOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) return existing.CategoryId;
            var category = new ServiceCategory { CategoryId = Guid.NewGuid(), Name = name, IsActive = true };
            db.ServiceCategories.Add(category);
            db.SaveChanges();
            return category.CategoryId;
        }
        var vehicle = Category("Vehicle Service");
        Category("Electrical");
        var admin = db.Users.Where(x => x.NormalizedLoginIdentifier == AdminEmail).Select(x => (Guid?)x.UserId).SingleOrDefault();
        if (admin is null)
        {
            admin = Guid.NewGuid();
            db.Users.Add(new User { UserId = admin.Value, LoginIdentifier = AdminEmail, NormalizedLoginIdentifier = AdminEmail,
                AccountStatus = "active", Credential = new UserCredential { PasswordHash = "synthetic-admin-hash" } });
            db.UserRoles.Add(new UserRole { UserId = admin.Value, RoleId = adminRole });
            db.SaveChanges();
        }
        // The Admin's catalog for Vehicle Service, with authorised labour prices (as in production).
        CatalogService Service(Guid category, string name, decimal price)
        {
            var existing = db.Services.AsNoTracking().SingleOrDefault(x => x.CategoryId == category && x.Name == name);
            if (existing is not null)
                return new(existing.ServiceId, existing.FixedLabourChargeLkr!.Value, existing.LabourPriceVersionId!.Value);
            // In the order the Admin's labour price workflow writes them: the service, its immutable
            // price version, then the service's current price pointing at that version.
            var id = Guid.NewGuid();
            var version = Guid.NewGuid();
            var entry = new ServiceCatalogEntry { ServiceId = id, CategoryId = category, Name = name, IsActive = true,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.Services.Add(entry);
            db.SaveChanges();
            db.ServiceLabourChargeVersions.Add(new ServiceLabourChargeVersion { VersionId = version, ServiceId = id,
                AmountLkr = price, ChangedByAdminUserId = admin.Value, EffectiveAtUtc = DateTime.UtcNow.AddDays(-1) });
            db.SaveChanges();
            entry.FixedLabourChargeLkr = price;
            entry.LabourPriceVersionId = version;
            db.SaveChanges();
            return new(id, price, version);
        }
        var battery = Service(vehicle, "Battery replacement", 2000m);
        var minorRepair = Service(vehicle, "Minor vehicle repair", 4000m);
        return (admin.Value, vehicle, battery, minorRepair);
    }

    private HttpClient ProviderApp(Guid userId) => Client(userId, ("normal_user", "shared"), ("service_provider", "nearfix"));

    private HttpClient Client(Guid user, params (string Role, string Scope)[] roles)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.ToString(),
            ["role"] = roles.Select(x => x.Role).ToArray(),
            ["role_scopes"] = roles.Select(x => new Dictionary<string, string> { ["roleCode"] = x.Role, ["scope"] = x.Scope }).ToArray()
        };
        if (roles.Any(x => x.Role == "admin"))
        {
            var session = Guid.NewGuid();
            claims["sid"] = session.ToString("D");
            var now = DateTime.UtcNow;
            using var db = Db();
            db.AdminSessions.Add(new AdminSession { SessionId = session, UserId = user, CreatedAtUtc = now,
                LastActivityAtUtc = now, AbsoluteExpiresAtUtc = now.AddHours(1) });
            db.SaveChanges();
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = Issuer, Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1), NotBefore = DateTime.UtcNow.AddMinutes(-1), Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
        var client = _host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private AranDbContext Db() => new(_options);

    public virtual void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _codes = new(StringComparer.OrdinalIgnoreCase);

        public string CodeFor(string email) => _codes[email];

        public Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        {
            var code = Regex.Match(messageBody, "\\b[0-9]{6}\\b");
            if (code.Success) _codes[recipientEmail] = code.Value;
            return Task.CompletedTask;
        }
    }
}

public sealed class ProviderLocationWorkflowSqliteTests : ProviderLocationWorkflowTestsBase
{
    private readonly SqliteTestDatabase _database;

    public ProviderLocationWorkflowSqliteTests() : this(new SqliteTestDatabase()) { }

    private ProviderLocationWorkflowSqliteTests(SqliteTestDatabase database)
        : base(database.Use, services => services.AddScoped(_ => database.Open())) => _database = database;

    [Fact]
    public Task RegisteredDistrictBecomesTheProviderLocationAndDiscoveryCoverage()
        => RegisteredDistrictBecomesTheProviderLocationAndDiscoveryCoverageScenario();

    [Fact]
    public Task ApprovedProviderCorrectsAWrongDistrictWithoutRegisteringAgain()
        => ApprovedProviderCorrectsAWrongDistrictWithoutRegisteringAgainScenario();

    [Fact]
    public Task OlderApprovalWithoutACentreIsFoundAndBookedInItsApplicationDistrict()
        => OlderApprovalWithoutACentreIsFoundAndBookedInItsApplicationDistrictScenario();

    [Fact]
    public Task ProviderWithoutAnyRegisteredDistrictIsNotListedByLocation()
        => ProviderWithoutAnyRegisteredDistrictIsNotListedByLocationScenario();

    [Fact]
    public Task ApprovedProviderChoosesServicesAndReceivesACustomerBooking()
        => ApprovedProviderChoosesServicesAndReceivesACustomerBookingScenario();

    [Fact]
    public Task OnlineProviderWithoutChosenServicesIsBookableForTheirCategory()
        => OnlineProviderWithoutChosenServicesIsBookableForTheirCategoryScenario();

    public override void Dispose()
    {
        base.Dispose();
        _database.Dispose();
    }

    private sealed class SqliteTestDatabase : IDisposable
    {
        private readonly string _connectionString = $"Data Source=ProviderLocation-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=10";
        private readonly SqliteConnection _anchor;

        public SqliteTestDatabase()
        {
            _anchor = Open();
            using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_anchor)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options);
            db.Database.EnsureCreated();
        }

        public void Use(DbContextOptionsBuilder options, IServiceProvider? services)
            => options.UseSqlite(services?.GetRequiredService<SqliteConnection>() ?? _anchor)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands);

        public SqliteConnection Open()
        {
            var connection = new SqliteConnection(_connectionString);
            connection.Open();
            SqliteTestCompatibility.Register(connection);
            return connection;
        }

        public void Dispose() => _anchor.Dispose();
    }
}

[Collection(nameof(PostgresTestDatabase))]
public sealed class ProviderLocationWorkflowPostgresTests(PostgresTestDatabase database)
    : ProviderLocationWorkflowTestsBase((options, _) => options.UseNpgsql(database.ConnectionString!))
{
    [PostgresFact]
    public Task RegisteredDistrictBecomesTheProviderLocationAndDiscoveryCoverage()
        => RegisteredDistrictBecomesTheProviderLocationAndDiscoveryCoverageScenario();

    [PostgresFact]
    public Task ApprovedProviderCorrectsAWrongDistrictWithoutRegisteringAgain()
        => ApprovedProviderCorrectsAWrongDistrictWithoutRegisteringAgainScenario();

    [PostgresFact]
    public Task OlderApprovalWithoutACentreIsFoundAndBookedInItsApplicationDistrict()
        => OlderApprovalWithoutACentreIsFoundAndBookedInItsApplicationDistrictScenario();

    // ProviderWithoutAnyRegisteredDistrictIsNotListedByLocation runs on SQLite only: PostgreSQL
    // refuses to clear a submitted application's district ("Submitted professional information is
    // immutable"), which is how that scenario sets up an application without one.

    [PostgresFact]
    public Task ApprovedProviderChoosesServicesAndReceivesACustomerBooking()
        => ApprovedProviderChoosesServicesAndReceivesACustomerBookingScenario();

    [PostgresFact]
    public Task OnlineProviderWithoutChosenServicesIsBookableForTheirCategory()
        => OnlineProviderWithoutChosenServicesIsBookableForTheirCategoryScenario();
}

/// <summary>Runs only when <see cref="PostgresTestDatabase.Variable"/> is set.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresTestDatabase.Variable)))
            Skip = $"Set {PostgresTestDatabase.Variable} to a local PostgreSQL test server to run.";
    }
}

[CollectionDefinition(nameof(PostgresTestDatabase))]
public sealed class PostgresTestDatabaseCollection : ICollectionFixture<PostgresTestDatabase>;

/// <summary>
/// A throwaway database on a local PostgreSQL server, built from the application's migrations
/// and dropped afterwards. It never reads application configuration or user secrets, and it
/// refuses any server that is not on this machine, so it cannot reach a shared or production database.
/// </summary>
public sealed class PostgresTestDatabase : IDisposable
{
    public const string Variable = "ARAN_TEST_POSTGRES";
    private readonly string? _serverConnection;
    private readonly string? _name;

    public PostgresTestDatabase()
    {
        var configured = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(configured)) return;
        var builder = new NpgsqlConnectionStringBuilder(configured);
        if (builder.Host is not ("localhost" or "127.0.0.1" or "::1"))
            throw new InvalidOperationException($"{Variable} must name a PostgreSQL server on this machine, never a shared or production database.");
        _serverConnection = builder.ConnectionString;
        _name = $"aran_location_test_{Guid.NewGuid():N}";
        Execute($"CREATE DATABASE \"{_name}\"");
        builder.Database = _name;
        ConnectionString = builder.ConnectionString;
        try
        {
            Migrate(ConnectionString);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string? ConnectionString { get; }

    private static void Migrate(string connectionString)
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseNpgsql(connectionString).Options);
        var migrator = db.GetService<IMigrator>();
        // Later migrations verify two things the production (Supabase) database already had before
        // they ran: row level security on the Authentication tables, and the five platform roles,
        // which were inserted outside the migrations. A fresh PostgreSQL database gets them here.
        migrator.Migrate("20261126163906_SecureEmailOtpChallenges");
        db.Database.ExecuteSqlRaw("""
            ALTER TABLE public.users ENABLE ROW LEVEL SECURITY;
            ALTER TABLE public.roles ENABLE ROW LEVEL SECURITY;
            ALTER TABLE public.user_roles ENABLE ROW LEVEL SECURITY;
            INSERT INTO public.roles (role_code, scope) VALUES ('admin', 'shared'), ('normal_user', 'shared'),
                ('service_provider', 'nearfix'), ('volunteer', 'rescuelink'), ('donor', 'rescuelink');
            """);
        migrator.Migrate();
    }

    private void Execute(string sql)
    {
        using var connection = new NpgsqlConnection(_serverConnection);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_name is null) return;
        NpgsqlConnection.ClearAllPools();
        Execute($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
    }
}

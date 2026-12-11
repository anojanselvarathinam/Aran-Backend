using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aran.Api.Configuration;
using Aran.Api.Controllers;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class ProfileTests : IDisposable
{
    private const string Route = "/api/profiles/me";
    private const string OriginalImage = "https://images.example.test/original.png";
    private static readonly DateTimeOffset Created = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AranDbContext> _options;
    private readonly Guid _owner = Guid.NewGuid(), _other = Guid.NewGuid();
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new();
    private readonly IHost _host;
    private readonly HttpClient _client;

    public ProfileTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        _options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        using (var db = new AranDbContext(_options))
        {
            db.Database.EnsureCreated();
            foreach (var id in new[] { _owner, _other })
                db.Users.Add(new User
                {
                    UserId = id, LoginIdentifier = id + "@example.test", NormalizedLoginIdentifier = id + "@example.test",
                    AccountStatus = "active", CreatedAt = Created, UpdatedAt = Created,
                    Credential = new UserCredential { PasswordHash = "private-password-hash", CreatedAt = Created },
                    Profile = new UserProfile { DisplayName = id == _owner ? "Owner" : "Other",
                        ProfileImageUrl = OriginalImage, CreatedAt = Created, UpdatedAt = Created }
                });
            db.SaveChanges();
        }
        _host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddDbContext<AranDbContext>(options => options.UseSqlite(_connection)
                .AddInterceptors(SqliteTestCompatibility.SchemaCommands));
            services.AddSingleton<TimeProvider>(_clock);
            services.AddProfileServices();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true, IssuerSigningKey = _key,
                    ValidateIssuer = true, ValidIssuer = "profile-tests",
                    ValidateAudience = true, ValidAudience = "profile-tests",
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero
                };
            });
            services.AddAuthorization();
            services.AddControllers().AddApplicationPart(typeof(ProfilesController).Assembly);
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).Start();
        _client = _host.GetTestClient();
    }

    [Fact]
    public async Task GetReturnsOnlyOwnProfileFieldsWithoutCachingOrSensitiveInformation()
    {
        Authorize(_owner.ToString());
        var response = await _client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPrivate(response);
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.Equal(new[] { "createdAt", "displayName", "profileImageUrl", "updatedAt" },
            json.RootElement.EnumerateObject().Select(x => x.Name).Order());
        Assert.DoesNotContain("private-password-hash", text);
        Assert.DoesNotContain("@example.test", text);
        Assert.DoesNotContain(_owner.ToString(), text);
        Assert.DoesNotContain(_other.ToString(), text);
        var profile = await response.Content.ReadFromJsonAsync<ProfileResponse>();
        Assert.Equal(new ProfileResponse("Owner", OriginalImage, Created, Created), profile);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    public async Task EveryEndpointRequiresValidAuthenticationAndUnambiguousSubject(string method)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method)).StatusCode);
        Authorize(_owner.ToString(), invalidSignature: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method)).StatusCode);
        Authorize(_owner.ToString(), expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method)).StatusCode);
        foreach (var subject in new string?[] { null, "invalid", Guid.Empty.ToString() })
        {
            Authorize(subject);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(method)).StatusCode);
        }
        Authorize(_owner.ToString(), issuer: "wrong-issuer");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method)).StatusCode);
        Authorize(_owner.ToString(), audience: "wrong-audience");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method)).StatusCode);
        using var db = new AranDbContext(_options);
        Assert.Equal("Owner", (await db.UserProfiles.FindAsync(_owner))!.DisplayName);
        Assert.Equal(Created, (await db.UserProfiles.FindAsync(_owner))!.UpdatedAt);
    }

    [Theory]
    [InlineData("normal_user")]
    [InlineData("admin")]
    public async Task HeadersAndQueryCannotSelectAnotherOwnerEvenForAdmin(string role)
    {
        Authorize(_owner.ToString(), role);
        _client.DefaultRequestHeaders.Add("X-User-Id", _other.ToString());
        var suffix = $"?userId={_other}";
        Assert.Equal("Owner", (await _client.GetFromJsonAsync<ProfileResponse>(Route + suffix))!.DisplayName);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync(Route + suffix, new { displayName = "Changed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsync(Route + "/image" + suffix,
            JsonContent.Create(new { profileImageUrl = "https://example.test/new.png" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/profiles/{_other}")).StatusCode);
        using var db = new AranDbContext(_options);
        var foreign = await db.UserProfiles.FindAsync(_other);
        Assert.Equal("Other", foreign!.DisplayName);
        Assert.Equal(OriginalImage, foreign.ProfileImageUrl);
        Assert.Equal(Created, foreign.UpdatedAt);
        Assert.Equal("Changed", (await db.UserProfiles.FindAsync(_owner))!.DisplayName);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    public async Task MissingProfileReturns404WithoutCreatingOne(string method)
    {
        using (var db = new AranDbContext(_options))
            await db.UserProfiles.Where(x => x.UserId == _owner).ExecuteDeleteAsync();
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(method)).StatusCode);
        using var observer = new AranDbContext(_options);
        Assert.False(await observer.UserProfiles.AnyAsync(x => x.UserId == _owner));
        Assert.True(await observer.Users.AnyAsync(x => x.UserId == _owner));
    }

    [Theory]
    [InlineData("  New Name  ", "New Name")]
    [InlineData("\t Name \r\n", "Name")]
    [InlineData("தமிழ் නම", "தமிழ் නම")]
    [InlineData("O'Connor-Smith", "O'Connor-Smith")]
    public async Task NameUpdateTrimsAndPreservesOtherFields(string input, string expected)
    {
        Authorize(_owner.ToString());
        var response = await _client.PutAsJsonAsync(Route, new { displayName = input });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPrivate(response);
        var profile = await response.Content.ReadFromJsonAsync<ProfileResponse>();
        Assert.Equal(new ProfileResponse(expected, OriginalImage, Created, _clock.Utc), profile);
        using var db = new AranDbContext(_options);
        var saved = await db.UserProfiles.FindAsync(_owner);
        Assert.Equal(expected, saved!.DisplayName);
        Assert.Equal(OriginalImage, saved.ProfileImageUrl);
        Assert.Equal(Created, saved.CreatedAt);
        Assert.Equal(_clock.Utc, saved.UpdatedAt);
        Assert.Equal(Created, (await db.Users.FindAsync(_owner))!.UpdatedAt);
    }

    [Fact]
    public async Task OwnerCanSaveAndReadBackTheirOwnMobileNumber()
    {
        Authorize(_owner.ToString());
        var response = await _client.PutAsJsonAsync(Route, new { displayName = "Owner", mobileNumber = "077 123 4567" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contact = await (await _client.GetAsync(Route + "/contact")).Content.ReadFromJsonAsync<ProfileContactResponse>();
        Assert.Equal(new ProfileContactResponse(_owner + "@example.test", "+94771234567"), contact);
        using var db = new AranDbContext(_options);
        Assert.Null((await db.UserProfiles.FindAsync(_other))!.MobileNumber);

        // Omitting the number keeps the saved one.
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync(Route, new { displayName = "Renamed" })).StatusCode);
        using var after = new AranDbContext(_options);
        Assert.Equal("+94771234567", (await after.UserProfiles.FindAsync(_owner))!.MobileNumber);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("+1 555 123 4567")]
    [InlineData("0112345678")]
    public async Task InvalidMobileNumbersReturn400WithoutMutatingProfile(string mobile)
    {
        Authorize(_owner.ToString());
        var response = await _client.PutAsJsonAsync(Route, new { displayName = "Changed", mobileNumber = mobile });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchanged();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("Name\nOther")]
    [InlineData("Na\0me")]
    public async Task InvalidNamesReturn400WithoutMutatingProfile(string? name)
    {
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(Route, new { displayName = name })).StatusCode);
        await AssertUnchanged();
    }

    [Fact]
    public async Task NameLengthBoundaryAndOmittedNameAreValidated()
    {
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(Route, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(Route, new { displayName = new string('a', 101) })).StatusCode);
        await AssertUnchanged();
        var response = await _client.PutAsJsonAsync(Route, new { displayName = " " + new string('a', 100) + " " });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new string('a', 100), (await response.Content.ReadFromJsonAsync<ProfileResponse>())!.DisplayName);
    }

    [Theory]
    [InlineData("https://example.test/avatar.png")]
    [InlineData("https://example.test:8443/avatar?id=1")]
    [InlineData("https://example.test/people/@avatar")]
    [InlineData("https://example.test/a%20b.png")]
    [InlineData("https://127.0.0.1/avatar.png")]
    public async Task AbsoluteHttpsImageUrlIsStoredWithoutFetching(string url)
    {
        Authorize(_owner.ToString());
        var response = await _client.PatchAsync(Route + "/image", JsonContent.Create(new { profileImageUrl = url }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPrivate(response);
        Assert.Equal(new ProfileResponse("Owner", url, Created, _clock.Utc), await response.Content.ReadFromJsonAsync<ProfileResponse>());
        using var db = new AranDbContext(_options);
        Assert.Equal(url, (await db.UserProfiles.FindAsync(_owner))!.ProfileImageUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/image.png")]
    [InlineData("//example.test/image.png")]
    [InlineData("http://example.test/image.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("file:///tmp/image.png")]
    [InlineData("https://user:password@example.test/image.png")]
    [InlineData("https://user@example.test/image.png")]
    [InlineData("https://@example.test/image.png")]
    [InlineData("https://example.test/a b.png")]
    [InlineData("https://example.test/\nimage.png")]
    [InlineData("https:\\example.test\\image.png")]
    [InlineData("https://")]
    [InlineData("https://example.test:99999/image.png")]
    public async Task InvalidImageUrlsReturn400WithoutMutation(string url)
    {
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PatchAsync(Route + "/image",
            JsonContent.Create(new { profileImageUrl = url }))).StatusCode);
        await AssertUnchanged();
    }

    [Fact]
    public async Task ImageRemovalRequiresExplicitNullAndPreservesNameAndCreationTime()
    {
        Authorize(_owner.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PatchAsync(Route + "/image", JsonContent.Create(new { }))).StatusCode);
        await AssertUnchanged();
        var response = await _client.PatchAsync(Route + "/image", JsonContent.Create(new { profileImageUrl = (string?)null }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new ProfileResponse("Owner", null, Created, _clock.Utc), await response.Content.ReadFromJsonAsync<ProfileResponse>());
        using var db = new AranDbContext(_options);
        Assert.Null((await db.UserProfiles.FindAsync(_owner))!.ProfileImageUrl);
    }

    [Theory]
    [InlineData("PUT", "userId")]
    [InlineData("PUT", "roles")]
    [InlineData("PUT", "accountStatus")]
    [InlineData("PUT", "passwordHash")]
    [InlineData("PUT", "createdAt")]
    [InlineData("PUT", "updatedAt")]
    [InlineData("PUT", "profileImageUrl")]
    [InlineData("PATCH", "displayName")]
    [InlineData("PATCH", "userId")]
    [InlineData("PATCH", "updatedAt")]
    public async Task UnknownFieldsAreRejectedInsteadOfMassAssigned(string method, string extra)
    {
        Authorize(_owner.ToString(), "admin");
        var body = method == "PUT" ? new Dictionary<string, object?> { ["displayName"] = "Changed" }
            : new Dictionary<string, object?> { ["profileImageUrl"] = null };
        body[extra] = _other.ToString();
        var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method),
            Route + (method == "PATCH" ? "/image" : "")) { Content = JsonContent.Create(body) });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchanged();
    }

    [Theory]
    [InlineData("PUT", "null")]
    [InlineData("PATCH", "null")]
    [InlineData("PUT", "{\"displayName\":42}")]
    [InlineData("PATCH", "{\"profileImageUrl\":42}")]
    [InlineData("PUT", "{")]
    public async Task MalformedBodiesAreRejected(string method, string json)
    {
        Authorize(_owner.ToString());
        var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method),
            Route + (method == "PATCH" ? "/image" : "")) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchanged();
    }

    [Fact]
    public async Task ServiceRejectsUntrustedOrAmbiguousIdentityForEveryOperation()
    {
        using var db = new AranDbContext(_options);
        foreach (var principal in new[]
        {
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _owner.ToString())])),
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _owner.ToString()), new Claim("sub", _other.ToString())], "test")),
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _owner.ToString())], "test"))
        })
        {
            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = principal } };
            var service = new ProfileService(db, _clock, accessor);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAsync());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdateAsync(new() { DisplayName = "Changed" }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdateImageAsync(new() { ProfileImageUrl = null }));
        }
        await AssertUnchanged();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NarrowUpdatesRespectCallerTransactionAndDoNotFlushTrackedChanges(bool image, bool commit)
    {
        using (var db = new AranDbContext(_options))
        {
            var tracked = (await db.UserProfiles.FindAsync(_owner))!;
            tracked.CreatedAt = Created.AddYears(-1);
            (await db.Users.FindAsync(_owner))!.AccountStatus = "suspended";
            await using var transaction = await db.Database.BeginTransactionAsync();
            var service = Service(db);
            if (image) await service.UpdateImageAsync(new() { ProfileImageUrl = null });
            else await service.UpdateAsync(new() { DisplayName = "Changed" });
            var current = await service.GetAsync();
            Assert.Equal(Created, current!.CreatedAt);
            Assert.Equal(_clock.Utc, current.UpdatedAt);
            Assert.Equal("active", await db.Users.AsNoTracking().Where(x => x.UserId == _owner).Select(x => x.AccountStatus).SingleAsync());
            if (commit) await transaction.CommitAsync();
            else await transaction.RollbackAsync();
        }
        using var observer = new AranDbContext(_options);
        var saved = (await observer.UserProfiles.FindAsync(_owner))!;
        Assert.Equal(commit && !image ? "Changed" : "Owner", saved.DisplayName);
        Assert.Equal(commit && image ? null : OriginalImage, saved.ProfileImageUrl);
        Assert.Equal(commit ? _clock.Utc : Created, saved.UpdatedAt);
        Assert.Equal(Created, saved.CreatedAt);
        Assert.Equal("active", (await observer.Users.FindAsync(_owner))!.AccountStatus);
    }

    [Fact]
    public async Task SequentialFieldUpdatesDoNotOverwriteEachOtherOrCreationTime()
    {
        using var first = new AranDbContext(_options);
        using var second = new AranDbContext(_options);
        await first.UserProfiles.FindAsync(_owner);
        await second.UserProfiles.FindAsync(_owner);
        await Service(first).UpdateAsync(new() { DisplayName = "Changed" });
        _clock.Utc = _clock.Utc.AddHours(1);
        var profile = await Service(second).UpdateImageAsync(new() { ProfileImageUrl = null });
        Assert.Equal(new ProfileResponse("Changed", null, Created, _clock.Utc), profile);
    }

    [Fact]
    public async Task ServiceValidationAndCancellationDoNotPersistChanges()
    {
        using var db = new AranDbContext(_options);
        var service = Service(db);
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateAsync(new() { DisplayName = " " }));
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateImageAsync(new() { ProfileImageUrl = "http://example.test" }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.UpdateAsync(new() { DisplayName = "Changed" }, new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.UpdateImageAsync(new() { ProfileImageUrl = null }, new CancellationToken(true)));
        await AssertUnchanged();
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    public async Task FailedStatementRollsBackBothFieldAndTimestampAndReturnsSafe503(string method)
    {
        using (var db = new AranDbContext(_options))
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_profile_update AFTER UPDATE ON user_profiles BEGIN SELECT RAISE(ABORT, 'private database details'); END;");
        Authorize(_owner.ToString());
        var response = await Send(method);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private database details", body);
        Assert.DoesNotContain("SQLite", body);
        await AssertUnchanged();
    }

    private async Task AssertUnchanged()
    {
        using var db = new AranDbContext(_options);
        var profile = (await db.UserProfiles.FindAsync(_owner))!;
        Assert.Equal("Owner", profile.DisplayName);
        Assert.Equal(OriginalImage, profile.ProfileImageUrl);
        Assert.Equal(Created, profile.CreatedAt);
        Assert.Equal(Created, profile.UpdatedAt);
        Assert.Equal("active", (await db.Users.FindAsync(_owner))!.AccountStatus);
        Assert.Equal("private-password-hash", (await db.UserCredentials.FindAsync(_owner))!.PasswordHash);
    }

    private ProfileService Service(AranDbContext db) => new(db, _clock, new HttpContextAccessor
    {
        HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", _owner.ToString())], "test")) }
    });

    private Task<HttpResponseMessage> Send(string method) => method switch
    {
        "GET" => _client.GetAsync(Route),
        "PUT" => _client.PutAsJsonAsync(Route, new { displayName = "Changed" }),
        _ => _client.PatchAsync(Route + "/image", JsonContent.Create(new { profileImageUrl = (string?)null }))
    };

    private static void AssertPrivate(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(response.Headers.CacheControl.NoCache);
    }

    private void Authorize(string? subject, string role = "normal_user", bool invalidSignature = false,
        bool expired = false, string issuer = "profile-tests", string audience = "profile-tests")
    {
        var claims = new Dictionary<string, object> { ["role"] = role };
        if (subject is not null) claims["sub"] = subject;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-10), NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = expired ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(invalidSignature ? new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) : _key,
                SecurityAlgorithms.HmacSha256)
        });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose()
    {
        _client.Dispose();
        _host.Dispose();
        _connection.Dispose();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}

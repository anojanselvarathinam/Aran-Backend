using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingSummaryStartupTests
{
    private const string Enabled = "NearFix:BookingSummary:Enabled";
    private const string Issuer = "https://issuer.example.test/";
    private const string Audience = "booking-summary-test";
    private const string IssuerKey = "Authentication:Jwt:Issuer";
    private const string AudienceKey = "Authentication:Jwt:Audience";
    private const string SourceKey = "Authentication:Jwt:SigningKeySource";
    private const string PathKey = "Authentication:Jwt:SigningKeyPath";

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Startup_DisabledDoesNotRequireJwtConfigurationOrMapRoute(string? setting)
    {
        var builder = CreateBuilder(new Dictionary<string, string?> { [Enabled] = setting });
        var enabled = builder.AddNearFixBookingSummary();
        Assert.False(enabled);
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(JwtBookingActorResolver));

        await using var app = await StartAsync(builder, enabled);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(BookingPath(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(Enabled, "invalid")]
    [InlineData(IssuerKey, null)]
    [InlineData(IssuerKey, "http://issuer.example.test")]
    [InlineData(AudienceKey, " ")]
    [InlineData(SourceKey, null)]
    [InlineData(SourceKey, "unsupported")]
    [InlineData(PathKey, null)]
    public void Startup_RejectsMissingOrInvalidSettings(string setting, string? value)
    {
        var settings = EnabledSettings();
        settings[setting] = value;
        var builder = CreateBuilder(settings);

        var error = Assert.Throws<InvalidOperationException>(() => builder.AddNearFixBookingSummary());

        Assert.Contains(setting, error.Message);
    }

    [Fact]
    public void Startup_RejectsUnusablePemWithoutEchoingPathOrContents()
    {
        const string fakeContents = "invalid-test-pem";
        using var pem = new TemporaryPemFile(fakeContents);
        var settings = EnabledSettings();
        settings[PathKey] = pem.Path;
        var builder = CreateBuilder(settings);

        var error = Assert.Throws<InvalidOperationException>(() => builder.AddNearFixBookingSummary());

        Assert.Contains(PathKey, error.Message);
        Assert.DoesNotContain(pem.Path, error.Message);
        Assert.DoesNotContain(fakeContents, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task Startup_EnabledRegistersProtectedRouteWithConfiguredPublicKey()
    {
        using var privateKey = RSA.Create(2048);
        using var pem = new TemporaryPemFile(privateKey.ExportSubjectPublicKeyInfoPem());
        var settings = EnabledSettings();
        settings[PathKey] = pem.Path;
        var builder = CreateBuilder(settings);
        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AranDbContext>(options => options.UseInMemoryDatabase(databaseName));

        var enabled = builder.AddNearFixBookingSummary();
        Assert.True(enabled);
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(IBookingActorLookup)
            && descriptor.ImplementationType == typeof(SqlServerBookingActorLookup)
            && descriptor.Lifetime == ServiceLifetime.Scoped);

        await using var app = await StartAsync(builder, enabled);
        const string subject = "startup-test-customer";
        var booking = new Booking { CustomerId = Guid.NewGuid(), ProviderId = Guid.NewGuid(), ServiceName = "Test repair" };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            context.Add(booking);
            context.Add(new BookingActorMapping
            {
                Issuer = Issuer, Subject = subject, ParticipantId = booking.CustomerId, Role = BookingActorRole.Customer
            });
            await context.SaveChangesAsync();
        }

        using var client = app.GetTestClient();
        using var unauthenticated = await client.GetAsync(BookingPath(booking.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(privateKey), SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, BookingPath(booking.Id));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var authenticated = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
    }

    private static WebApplicationBuilder CreateBuilder(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers();
        return builder;
    }

    private static async Task<WebApplication> StartAsync(WebApplicationBuilder builder, bool enabled)
    {
        var app = builder.Build();
        if (enabled)
            app.UseAuthentication();
        app.UseAuthorization();
        if (enabled)
            app.MapNearFixBookingSummary();
        await app.StartAsync();
        return app;
    }

    private static Dictionary<string, string?> EnabledSettings() => new()
    {
        [Enabled] = "true",
        [IssuerKey] = Issuer,
        [AudienceKey] = Audience,
        [SourceKey] = "RsaPublicKeyPemFile"
    };

    private static string BookingPath(Guid id) => $"/api/nearfix/bookings/{id}";

    private sealed class TemporaryPemFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.GetTempFileName();

        public TemporaryPemFile(string contents) => File.WriteAllText(Path, contents);

        public void Dispose() => File.Delete(Path);
    }
}

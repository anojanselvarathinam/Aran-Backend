using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Modules.NearFix.ServiceDiscovery;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    private const string Issuer = "https://Issuer.example.test/";
    private const string Audience = "https://api.example.test";
    private const string Subject = "Test-Account ";
    private readonly SymmetricSecurityKey _trustedKey = NewSigningKey();

    [Fact]
    public async Task Handler_AcceptsValidTokenAndPreservesSubjectClaim()
    {
        await using var host = await CreateTestHostAsync();

        using var response = await SendAsync(host, CreateToken());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Subject, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("unsigned")]
    [InlineData("wrong-signature")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("expired")]
    [InlineData("missing-subject")]
    [InlineData("blank-subject")]
    [InlineData("wrong-subject-case")]
    public async Task Handler_RejectsInvalidTokens(string invalidCase)
    {
        await using var host = await CreateTestHostAsync();

        using var response = await SendAsync(host, CreateToken(invalidCase));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public void Registration_RequiresExplicitIssuerAudienceAndSigningKeys()
    {
        var authentication = new ServiceCollection().AddAuthentication();

        Assert.Throws<ArgumentException>("issuer",
            () => authentication.AddTrustedJwtBearer(" ", Audience, [_trustedKey]));
        Assert.Throws<ArgumentException>("audience",
            () => authentication.AddTrustedJwtBearer(Issuer, "", [_trustedKey]));
        Assert.Throws<ArgumentException>("trustedSigningKeys",
            () => authentication.AddTrustedJwtBearer(Issuer, Audience, []));
    }

    [Fact]
    public async Task ActorHandoff_UsesExactValidatedIdentityAndServerSideRole()
    {
        var actor = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var lookup = new RecordingLookup(actor);
        await using var host = await CreateTestHostAsync(lookup);

        using var response = await SendAsync(host, CreateToken(role: "Provider"), "/actor", conflictingHeaders: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(actor, await response.Content.ReadFromJsonAsync<BookingActor>());
        Assert.Equal((Issuer, Subject), Assert.Single(lookup.Calls));
    }

    [Fact]
    public async Task ActorHandoff_ReturnsNoActorForValidUnmappedIdentity()
    {
        var lookup = new RecordingLookup();
        await using var host = await CreateTestHostAsync(lookup);

        using var response = await SendAsync(host, CreateToken(), "/actor");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((Issuer, Subject), Assert.Single(lookup.Calls));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unsigned")]
    [InlineData("wrong-signature")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("expired")]
    [InlineData("missing-subject")]
    public async Task ActorHandoff_NeverLooksUpInvalidCredentials(string? invalidCase)
    {
        var lookup = new RecordingLookup(new BookingActor(Guid.NewGuid(), BookingActorRole.Customer));
        await using var host = await CreateTestHostAsync(lookup);

        using var response = await SendAsync(host, invalidCase is null ? null : CreateToken(invalidCase),
            "/actor", conflictingHeaders: true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(lookup.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingSummary_ReturnsOnlySummaryFieldsForBothParticipants(bool asProvider)
    {
        var booking = CreateBooking();
        var actor = asProvider
            ? new BookingActor(booking.ProviderId, BookingActorRole.Provider)
            : new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking);

        using var response = await SendAsync(host, CreateToken(), BookingPath(booking.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary = json.RootElement;
        Assert.Equal(new[] { "bookingId", "requestedAt", "serviceName", "status" },
            summary.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(booking.Id, summary.GetProperty("bookingId").GetGuid());
        Assert.Equal(booking.ServiceName, summary.GetProperty("serviceName").GetString());
        Assert.True(booking.RequestedAt.EqualsExact(summary.GetProperty("requestedAt").GetDateTimeOffset()));
        Assert.Equal("Pending provider confirmation", summary.GetProperty("status").GetString());
        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-signature")]
    public async Task BookingSummary_ChallengesMissingOrInvalidCredentials(string? invalidCase)
    {
        var booking = CreateBooking();
        var lookup = new RecordingLookup(new BookingActor(booking.CustomerId, BookingActorRole.Customer));
        await using var host = await CreateTestHostAsync(lookup, booking);

        using var response = await SendAsync(host, invalidCase is null ? null : CreateToken(invalidCase),
            BookingPath(booking.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
        Assert.Empty(lookup.Calls);
        await AssertSummaryBookingUnchangedAsync(host, booking);
    }

    [Fact]
    public async Task BookingSummary_UsesTheSameNotFoundResponseForAllDeniedReads()
    {
        var booking = CreateBooking();
        var customer = new BookingActor(booking.CustomerId, BookingActorRole.Customer);
        var token = CreateToken(role: "Customer");

        await using var customerHost = await CreateTestHostAsync(new RecordingLookup(customer), booking);
        using var missing = await SendAsync(customerHost, token, BookingPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Empty(missingBody);
        Assert.Equal("no-store", Assert.Single(missing.Headers.GetValues("Cache-Control")));
        Assert.False(missing.Headers.Contains("Link"));
        await AssertSummaryBookingUnchangedAsync(customerHost, booking);

        BookingActor?[] denied =
        [
            null,
            new BookingActor(Guid.NewGuid(), BookingActorRole.Customer),
            new BookingActor(Guid.NewGuid(), BookingActorRole.Provider),
            new BookingActor(booking.CustomerId, BookingActorRole.Provider),
            new BookingActor(booking.ProviderId, BookingActorRole.Customer)
        ];

        foreach (var actor in denied)
        {
            await using var host = await CreateTestHostAsync(new RecordingLookup(actor), booking);
            using var response = await SendAsync(host, token, BookingPath(booking.Id), conflictingHeaders: true);

            Assert.Equal(missing.StatusCode, response.StatusCode);
            Assert.Equal(missing.Content.Headers.ContentType, response.Content.Headers.ContentType);
            Assert.Equal(missingBody, await response.Content.ReadAsStringAsync());
            Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
            Assert.False(response.Headers.Contains("Link"));
            await AssertSummaryBookingUnchangedAsync(host, booking);
        }
    }

    private static async Task AssertSummaryBookingUnchangedAsync(WebApplication host, Booking expected)
    {
        var saved = await ReadBookingAsync(host, expected.Id);
        Assert.Equal(
            (expected.CustomerId, expected.ProviderId, expected.CategoryId, expected.ServiceName, expected.ServiceAreaKey),
            (saved.CustomerId, saved.ProviderId, saved.CategoryId, saved.ServiceName, saved.ServiceAreaKey));
        Assert.Equal(
            (expected.Status, expected.SelectedPaymentMethod, expected.WorkConfirmedAtUtc,
                expected.CashAcknowledgedAtUtc, expected.CompletedAtUtc),
            (saved.Status, saved.SelectedPaymentMethod, saved.WorkConfirmedAtUtc,
                saved.CashAcknowledgedAtUtc, saved.CompletedAtUtc));
        Assert.True(expected.RequestedAt.EqualsExact(saved.RequestedAt));
        Assert.True(expected.CreatedAtUtc.EqualsExact(saved.CreatedAtUtc));
    }

    private static string BookingPath(Guid id) => $"/api/nearfix/bookings/{id}";

    private static Booking CreateBooking() => new()
    {
        CustomerId = Guid.NewGuid(),
        ProviderId = Guid.NewGuid(),
        ServiceName = "Leak repair",
        ServiceAreaKey = "internal-area",
        RequestedAt = new DateTimeOffset(2030, 1, 2, 12, 30, 0, TimeSpan.FromHours(5.5))
    };

    private async Task<WebApplication> CreateTestHostAsync(
        IBookingActorLookup? lookup = null, Booking? booking = null, IBookingProviderProfileLookup? providerLookup = null,
        bool mapBookingStatus = false, bool mapBookingMessageSend = false, bool mapBookingMessageHistory = false, bool mapPaymentMethod = false, bool mapDemoCheckout = false, bool mapWorkConfirmation = false, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? workInterceptor = null, bool mapCashAcknowledgment = false, bool mapCompletion = false, bool mapReview = false, TimeProvider? bookingClock = null, IProviderDiscoverySource? discoverySource = null, IProviderProfileDetailsSource? profileSource = null, IServiceEstimateSource? estimateSource = null, bool mapBookingHistory = false, bool mapProviderBookingHistory = false, bool mapBookingDashboards = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddTrustedJwtBearer(Issuer, Audience, [_trustedKey]);
        builder.Services.AddAuthorization();
        if (discoverySource is not null)
            builder.Services.AddSingleton<IProviderDiscoverySource>(discoverySource);
        if (profileSource is not null)
            builder.Services.AddSingleton<IProviderProfileDetailsSource>(profileSource);
        if (estimateSource is not null)
            builder.Services.AddSingleton<IServiceEstimateSource>(estimateSource);
        if (booking is not null || providerLookup is not null || discoverySource is not null || profileSource is not null || estimateSource is not null || mapBookingHistory || mapProviderBookingHistory || mapBookingDashboards)
        {
            var databaseName = Guid.NewGuid().ToString();
            builder.Services.AddDbContext<AranDbContext>(options =>
            {
                options.UseInMemoryDatabase(databaseName);
                if (workInterceptor is not null)
                    options.AddInterceptors(workInterceptor);
            });
            builder.Services.AddSingleton<IBookingActorLookup>(lookup ?? throw new ArgumentNullException(nameof(lookup)));
            builder.Services.AddScoped<BookingActorResolver>();
            builder.Services.AddScoped<JwtBookingActorResolver>();
        }

        if (providerLookup is not null)
        {
            builder.Services.AddSingleton<IBookingProviderProfileLookup>(providerLookup);
            builder.Services.AddScoped(_ => new BookingService(bookingClock));
        }

        if (mapBookingMessageSend)
            builder.Services.AddScoped<BookingChatService>();

        if (mapWorkConfirmation || mapCashAcknowledgment)
            builder.Services.AddScoped<BookingConfirmationService>();

        if (mapCompletion)
            builder.Services.AddScoped<BookingCompletionService>();

        if (mapReview)
            builder.Services.AddScoped<Aran.Api.Modules.NearFix.Feedback.BookingReviewService>();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test", (HttpContext context) => context.User.FindFirst("sub")!.Value)
            .RequireAuthorization();
        if (lookup is not null)
        {
            var actorResolver = new JwtBookingActorResolver(new BookingActorResolver(lookup));
            app.MapGet("/actor", async (HttpContext context) =>
            {
                var actor = await actorResolver.ResolveAsync(context);
                return actor is { } resolved ? Results.Ok(resolved) : Results.NoContent();
            });
        }

        if (booking is not null)
        {
            app.MapNearFixBookingSummary();
            app.MapNearFixBookingMilestones();
            await using var scope = app.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            dbContext.Bookings.Add(booking);
            await dbContext.SaveChangesAsync();
        }

        if (providerLookup is not null)
            app.MapNearFixBookingCreation();

        if (mapBookingHistory)
            app.MapNearFixCustomerBookingHistory();

        if (mapProviderBookingHistory)
            app.MapNearFixProviderBookingHistory();

        if (mapBookingDashboards)
            app.MapNearFixBookingDashboards();

        if (discoverySource is not null)
            app.MapNearFixProviderDiscovery();

        if (profileSource is not null)
            app.MapNearFixProviderProfileDetails();

        if (estimateSource is not null)
            app.MapNearFixServiceEstimate();

        if (mapBookingStatus)
            app.MapNearFixBookingStatus();

        if (mapBookingMessageSend)
            app.MapNearFixBookingMessageSend();

        if (mapBookingMessageHistory)
        {
            app.MapNearFixBookingMessageHistory();
            app.MapNearFixBookingLatestMessage();
            app.MapNearFixBookingMessageCount();
            app.MapNearFixBookingMessageBatchCount();
            app.MapNearFixBookingTimeline();
        }

        if (mapPaymentMethod)
            app.MapNearFixBookingPaymentMethod();

        if (mapDemoCheckout)
            app.MapNearFixOnlineDemoCheckout();

        if (mapWorkConfirmation)
            app.MapNearFixWorkConfirmation();

        if (mapCashAcknowledgment)
            app.MapNearFixCashAcknowledgment();

        if (mapCompletion)
            app.MapNearFixBookingCompletion();

        if (mapReview)
        {
            app.MapNearFixBookingReview();
            app.MapNearFixBookingReviewReadback();
        }

        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        WebApplication host, string? token, string path = "/test", bool conflictingHeaders = false)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (conflictingHeaders)
        {
            request.Headers.Add("X-Role", "Provider");
            request.Headers.Add("X-Issuer", "https://untrusted.example.test");
            request.Headers.Add("X-Subject", "different-account");
        }
        return await client.SendAsync(request);
    }

    private string CreateToken(string? invalidCase = null, string? role = null)
    {
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = invalidCase == "wrong-issuer" ? "https://other.example.test" : Issuer,
            Audience = invalidCase == "wrong-audience" ? Audience + "/" : Audience,
            IssuedAt = now.AddMinutes(-2),
            NotBefore = now.AddMinutes(-2),
            Expires = invalidCase == "expired" ? now.AddSeconds(-30) : now.AddMinutes(2),
            SigningCredentials = invalidCase == "unsigned" ? null : new SigningCredentials(
                invalidCase == "wrong-signature" ? NewSigningKey() : _trustedKey, SecurityAlgorithms.HmacSha256)
        };

        if (invalidCase != "missing-subject")
        {
            var claimName = invalidCase == "wrong-subject-case" ? "SUB" : JwtRegisteredClaimNames.Sub;
            descriptor.Claims = new Dictionary<string, object>
            {
                [claimName] = invalidCase == "blank-subject" ? " " : Subject
            };
        }

        if (role is not null)
            descriptor.Claims!["role"] = role;

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed class RecordingLookup(BookingActor? actor = null) : IBookingActorLookup
    {
        public List<(string Issuer, string Subject)> Calls { get; } = [];

        public Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
            string issuer, string subject, CancellationToken cancellationToken)
        {
            Calls.Add((issuer, subject));
            IReadOnlyList<BookingActor> actors = actor is { } mapped && issuer == Issuer && subject == Subject
                ? [mapped]
                : [];
            return Task.FromResult(actors);
        }
    }

    private static SymmetricSecurityKey NewSigningKey() =>
        new(RandomNumberGenerator.GetBytes(32)) { KeyId = "test-signing-key" };
}

using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Aran.Api.Configuration;
using Aran.Api.Middleware;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed class IntegrationReadinessHttpTests
{
    [Fact]
    public async Task ExactOriginsPreflightAuthorizationAndErrorResponses()
    {
        using var host = await CreateHost();
        using var client = host.GetTestClient();
        client.BaseAddress = new Uri("https://localhost:7193");

        foreach (var origin in new[] { "http://localhost:54321", "http://localhost:4200" })
        {
            using var preflight = new HttpRequestMessage(HttpMethod.Options, "/protected");
            preflight.Headers.TryAddWithoutValidation("Origin", origin);
            preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
            preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "authorization,content-type,cache-control");
            using var preflightResponse = await client.SendAsync(preflight);
            Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
            Assert.Equal(origin, preflightResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());
            Assert.Contains("authorization", preflightResponse.Headers.GetValues("Access-Control-Allow-Headers").Single(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("content-type", preflightResponse.Headers.GetValues("Access-Control-Allow-Headers").Single(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("cache-control", preflightResponse.Headers.GetValues("Access-Control-Allow-Headers").Single(), StringComparison.OrdinalIgnoreCase);

            using var denied = new HttpRequestMessage(HttpMethod.Get, "/protected");
            denied.Headers.TryAddWithoutValidation("Origin", origin);
            using var deniedResponse = await client.SendAsync(denied);
            Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);
            Assert.Equal(origin, deniedResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());

            using var allowed = new HttpRequestMessage(HttpMethod.Get, "/protected");
            allowed.Headers.TryAddWithoutValidation("Origin", origin);
            allowed.Headers.TryAddWithoutValidation("Authorization", "Bearer good");
            using var allowedResponse = await client.SendAsync(allowed);
            Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        }

        using var unapproved = new HttpRequestMessage(HttpMethod.Options, "/protected");
        unapproved.Headers.TryAddWithoutValidation("Origin", "http://localhost:54322");
        unapproved.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
        using var unapprovedResponse = await client.SendAsync(unapproved);
        Assert.False(unapprovedResponse.Headers.Contains("Access-Control-Allow-Origin"));

        using var failed = new HttpRequestMessage(HttpMethod.Get, "/boom");
        failed.Headers.TryAddWithoutValidation("Origin", "http://localhost:54321");
        using var failedResponse = await client.SendAsync(failed);
        Assert.Equal(HttpStatusCode.InternalServerError, failedResponse.StatusCode);
        Assert.True(failedResponse.Headers.Contains("Access-Control-Allow-Origin"));
        var body = await failedResponse.Content.ReadAsStringAsync();
        Assert.Contains("An unexpected server error occurred.", body);
        Assert.DoesNotContain("secret-database-detail", body);
    }

    [Fact]
    public async Task LoginLimiterCountsFailedRequestsAndReturns429()
    {
        using var host = await CreateHost();
        using var client = host.GetTestClient();
        client.BaseAddress = new Uri("https://localhost:7193");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/login", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/login", null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/login", null)).StatusCode);
    }

    private static Task<IHost> CreateHost()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cors:AllowedOrigins:0"] = "http://localhost:54321",
            ["Cors:AllowedOrigins:1"] = "http://localhost:4200"
        }).Build();
        return new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddConfiguredCors(configuration);
                services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("test", _ => { });
                services.AddAuthorization();
                services.AddRateLimiter(options =>
                {
                    LoginRateLimitConfiguration.AddLoginPolicy(options, 2, 60);
                    options.OnRejected = (context, _) =>
                    {
                        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                        return ValueTask.CompletedTask;
                    };
                });
            }).Configure(app =>
            {
                app.UseMiddleware<ExceptionHandlingMiddleware>();
                app.UseRouting();
                app.UseCors(CorsConfiguration.PolicyName);
                app.UseHttpsRedirection();
                app.UseRateLimiter();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapGet("/protected", context => context.Response.WriteAsync("ok")).RequireAuthorization();
                    endpoints.MapGet("/boom", _ => throw new InvalidOperationException("secret-database-detail"));
                    endpoints.MapPost("/login", context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return context.Response.WriteAsync("Invalid email or password.");
                    }).RequireRateLimiting("login");
                });
            })).StartAsync();
    }

    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.Authorization != "Bearer good")
                return Task.FromResult(AuthenticateResult.NoResult());
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "member")], "test"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "test")));
        }
    }
}

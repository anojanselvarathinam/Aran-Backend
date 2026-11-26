using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Aran.UnitTests;

[CollectionDefinition("Isolated startup environment", DisableParallelization = true)]
public sealed class IsolatedStartupEnvironmentCollection
{
}

[Collection("Isolated startup environment")]
public sealed class BookingSummaryDefaultStartupTests
{
    private const string EnabledKey = "NearFix:BookingSummary:Enabled";

    private const string IssuerKey = "Authentication:Jwt:Issuer";

    [Fact]
    public async Task NormalStartup_DoesNotRegisterBookingSummaryWhenFlagIsUnset()
    {
        await WithIsolatedStartupAsync(enableSummary: false, factory =>
        {
            var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
            Assert.DoesNotContain(configuration.Providers, provider => provider.TryGet(EnabledKey, out _));
            using var scope = factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            Assert.True(dbContext.Database.IsNpgsql());
            Assert.Equal(OfflinePostgreSqlTestConfiguration.FakeConnectionString, dbContext.Database.GetConnectionString());
            Assert.EndsWith("_InitialPostgreSqlSchema", Assert.Single(dbContext.Database.GetMigrations()));

            var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
            Assert.Contains(endpoints, endpoint => endpoint.RoutePattern.RawText == "/api/nearfix/service-categories");
            Assert.DoesNotContain(endpoints, endpoint =>
                endpoint.RoutePattern.PathSegments is [var api, var nearFix, var bookings, var bookingId]
                && api.Parts is [RoutePatternLiteralPart { Content: "api" }]
                && nearFix.Parts is [RoutePatternLiteralPart { Content: "nearfix" }]
                && bookings.Parts is [RoutePatternLiteralPart { Content: "bookings" }]
                && bookingId.Parts is [RoutePatternParameterPart]
                && endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task NormalStartup_RegistersAnonymousServiceCategoriesGetByDefault()
    {
        await WithIsolatedStartupAsync(enableSummary: false, factory =>
        {
            var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
            var categories = Assert.Single(endpoints, endpoint =>
                endpoint.RoutePattern.RawText == "/api/nearfix/service-categories"
                && endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
            Assert.NotNull(categories.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task NormalStartup_DoesNotRegisterBookingCreation()
    {
        await WithIsolatedStartupAsync(enableSummary: false, factory =>
        {
            var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
            Assert.DoesNotContain(endpoints, endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
                return string.Equals(endpoint.RoutePattern.RawText?.Trim('/'), "api/nearfix/bookings",
                        StringComparison.OrdinalIgnoreCase)
                    && (methods is null or { Count: 0 } || methods.Contains("POST", StringComparer.OrdinalIgnoreCase));
            });
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task NormalStartup_RejectsEnabledBookingSummaryWithoutJwtIssuer()
    {
        await WithIsolatedStartupAsync(enableSummary: true, factory =>
        {
            var error = Record.Exception(() => _ = factory.Services);
            Assert.True(error is InvalidOperationException
                && error.Message == IssuerKey + " is required when booking summary is enabled.",
                $"Expected startup to reject missing {IssuerKey}.");
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")]
    public async Task NormalStartup_RegistersProtectedBookingSummaryWithValidJwtConfiguration(string environment)
    {
        using var rsa = RSA.Create(2048);
        var pemPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(pemPath, rsa.ExportSubjectPublicKeyInfoPem());
            await WithIsolatedStartupAsync(enableSummary: true, async factory =>
            {
                var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
                Assert.Contains(endpoints, endpoint =>
                    endpoint.RoutePattern.RawText == "/api/nearfix/bookings/{bookingId:guid}"
                    && endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);

                Assert.DoesNotContain(endpoints, endpoint =>
                {
                    var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
                    return string.Equals(endpoint.RoutePattern.RawText?.Trim('/'), "api/nearfix/bookings",
                            StringComparison.OrdinalIgnoreCase)
                        && (methods is null or { Count: 0 } || methods.Contains("POST", StringComparer.OrdinalIgnoreCase));
                });

                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                using var response = await client.GetAsync($"/api/nearfix/bookings/{Guid.NewGuid():D}");

                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
                Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));

                using var openApi = await client.GetAsync("/openapi/v1.json");
                if (environment == "Development")
                {
                    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
                    using var json = JsonDocument.Parse(await openApi.Content.ReadAsStringAsync());
                    AssertDevelopmentOpenApi(json.RootElement, summaryEnabled: true);
                }
                else
                {
                    Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);
                }
            }, builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseSetting(IssuerKey, "https://issuer.example.test/");
                builder.UseSetting("Authentication:Jwt:Audience", "booking-summary-test");
                builder.UseSetting("Authentication:Jwt:SigningKeySource", "RsaPublicKeyPemFile");
                builder.UseSetting("Authentication:Jwt:SigningKeyPath", pemPath);
            });
        }
        finally
        {
            File.Delete(pemPath);
        }
    }

    [Fact(Skip = "Legacy SQL Server startup test. Production startup now selects PostgreSQL.")]
    public async Task NormalStartup_AuthorizesBookingSummaryWithSqlServerActorMappings()
    {
        await using var connection = BookingSummaryLocalDbTests.CreateDisposableConnection();
        var connectionString = connection.ConnectionString;
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer(connection).Options;
        await BookingSummaryLocalDbTests.VerifyDisposableTargetAsync(connection, options);

        var issuer = $"https://nearfix-verification.invalid/{Guid.NewGuid():N}";
        const string audience = "nearfix-normal-startup-localdb";
        const string customer = "customer";
        const string unrelated = "unrelated";
        var booking = new Booking
        {
            CustomerId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            ServiceName = "Synthetic normal-startup repair",
            RequestedAt = new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.FromHours(5.5))
        };

        using var rsa = RSA.Create(2048);
        var pemPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(pemPath, rsa.ExportSubjectPublicKeyInfoPem());
            await using (var writer = new AranDbContext(options))
            {
                writer.Bookings.Add(booking);
                writer.AddRange(
                    new BookingActorMapping { Issuer = issuer, Subject = customer, ParticipantId = booking.CustomerId, Role = BookingActorRole.Customer },
                    new BookingActorMapping { Issuer = issuer, Subject = unrelated, ParticipantId = Guid.NewGuid(), Role = BookingActorRole.Customer });
                await writer.SaveChangesAsync();
            }

            await WithIsolatedStartupAsync(enableSummary: true, async factory =>
            {
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });

                using var allowed = await GetSummaryAsync(client, booking.Id, CreateToken(customer));
                await BookingSummaryLocalDbTests.AssertSummaryAsync(allowed, booking);

                var missingId = Guid.NewGuid();
                using var denied = await GetSummaryAsync(client, booking.Id, CreateToken(unrelated));
                using var missing = await GetSummaryAsync(client, missingId, CreateToken(customer));
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
                Assert.Equal(missing.StatusCode, denied.StatusCode);
                Assert.Equal(missing.Content.Headers.ContentType, denied.Content.Headers.ContentType);
                Assert.Empty(await missing.Content.ReadAsStringAsync());
                Assert.Empty(await denied.Content.ReadAsStringAsync());
            }, builder =>
            {
                builder.UseSetting("ConnectionStrings:AranDb", connectionString);
                builder.UseSetting(IssuerKey, issuer);
                builder.UseSetting("Authentication:Jwt:Audience", audience);
                builder.UseSetting("Authentication:Jwt:SigningKeySource", "RsaPublicKeyPemFile");
                builder.UseSetting("Authentication:Jwt:SigningKeyPath", pemPath);
            });
        }
        finally
        {
            try
            {
                await using var cleanup = new AranDbContext(options);
                await cleanup.Set<BookingActorMapping>().Where(row => row.Issuer == issuer).ExecuteDeleteAsync();
                await cleanup.Bookings.Where(row => row.Id == booking.Id).ExecuteDeleteAsync();
                Assert.False(await cleanup.Set<BookingActorMapping>().AnyAsync(row => row.Issuer == issuer));
                Assert.False(await cleanup.Bookings.AnyAsync(row => row.Id == booking.Id));
            }
            finally
            {
                File.Delete(pemPath);
                Assert.False(File.Exists(pemPath));
            }
        }

        string CreateToken(string subject) =>
            new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = subject }
            });
    }

    private static async Task<HttpResponseMessage> GetSummaryAsync(HttpClient client, Guid bookingId, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nearfix/bookings/{bookingId:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }


    [Fact]
    public async Task DevelopmentOpenApi_LeavesBookingSummaryAbsentByDefault()
    {
        await WithIsolatedStartupAsync(enableSummary: false, async factory =>
        {
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            using var response = await client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            AssertDevelopmentOpenApi(json.RootElement, summaryEnabled: false);
        }, builder => builder.UseEnvironment("Development"));
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Development", false)]
    [InlineData("Production", true)]
    public async Task NearFixDevelopmentApi_RespectsOptInAndUsesRealBearer(string environment, bool enabled)
    {
        const string issuer = "https://nearfix-dev-tests.example.test/";
        const string audience = "nearfix-development-tests";
        using var rsa = RSA.Create(2048);
        var pem = Path.GetTempFileName();
        try
        {
            File.WriteAllText(pem, rsa.ExportSubjectPublicKeyInfoPem());
            await WithIsolatedStartupAsync(false, async factory =>
            {
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
                });
                var routesEnabled = environment == "Development" && enabled;
                var id = Guid.NewGuid();
                var endpoints = new (string Path, string Method, string Success)[]
                {
                    ("/api/nearfix/bookings", "get", "200"),
                    ("/api/nearfix/provider/bookings", "get", "200"),
                    ("/api/nearfix/bookings/dashboard", "get", "200"),
                    ("/api/nearfix/provider/bookings/dashboard", "get", "200"),
                    ("/api/nearfix/bookings/dashboard/categories", "get", "200"),
                    ("/api/nearfix/provider/bookings/dashboard/categories", "get", "200"),
                    ("/api/nearfix/bookings/{bookingId}", "get", "200"),
                    ("/api/nearfix/bookings/{bookingId}/messages", "get", "200"),
                    ("/api/nearfix/bookings/{bookingId}/messages", "post", "201"),
                    ("/api/nearfix/bookings/{bookingId}/status", "patch", "204"),
                    ("/api/nearfix/bookings/{bookingId}/cash-acknowledgment", "put", "204"),
                    ("/api/nearfix/bookings/{bookingId}/payment-method", "put", "204"),
                    ("/api/nearfix/bookings/{bookingId}/online-demo-checkout", "post", "200"),
                    ("/api/nearfix/bookings/{bookingId}/work-confirmation", "put", "204"),
                    ("/api/nearfix/bookings/{bookingId}/completion", "put", "204"),
                    ("/api/nearfix/bookings/{bookingId}/review", "post", "201"),
                    ("/api/nearfix/bookings/{bookingId}/review", "get", "200")
                };
                foreach (var (path, method, _) in endpoints)
                {
                    using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()),
                        path.Replace("{bookingId}", id.ToString("D")));
                    using var response = await client.SendAsync(request);
                    Assert.Equal(routesEnabled ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, response.StatusCode);
                    if (routesEnabled)
                    {
                        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
                        Assert.True(response.Headers.CacheControl?.NoStore);
                    }
                }

                using var openApi = await client.GetAsync("/openapi/v1.json");
                if (environment != "Development")
                {
                    Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);
                    return;
                }
                Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
                using var document = JsonDocument.Parse(await openApi.Content.ReadAsStringAsync());
                if (!enabled)
                {
                    AssertDevelopmentOpenApi(document.RootElement, summaryEnabled: false);
                    return;
                }

                var schemes = factory.Services.GetRequiredService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>();
                var scheme = Assert.Single(await schemes.GetAllSchemesAsync());
                Assert.Equal(typeof(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler), scheme.HandlerType);

                using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, "/api/nearfix/bookings");
                invalidRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
                using var invalid = await client.SendAsync(invalidRequest);
                Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

                var paths = document.RootElement.GetProperty("paths");
                foreach (var (path, method, success) in endpoints)
                {
                    var operation = paths.GetProperty(path).GetProperty(method);
                    Assert.True(Assert.Single(operation.GetProperty("security").EnumerateArray()).TryGetProperty("Bearer", out _));
                    foreach (var code in new[] { success, "401", "403" })
                        Assert.True(operation.GetProperty("responses").TryGetProperty(code, out _), $"{method} {path}: {code}");
                }
                Assert.False(paths.GetProperty("/api/nearfix/bookings").TryGetProperty("post", out _));
                Assert.DoesNotContain(paths.EnumerateObject(), path => path.Name.StartsWith("/api/nearfix/providers", StringComparison.Ordinal));
                var history = paths.GetProperty("/api/nearfix/bookings").GetProperty("get");
                Assert.Equal(6, history.GetProperty("parameters").GetArrayLength());
                Assert.True(paths.GetProperty("/api/nearfix/bookings/{bookingId}/status")
                    .GetProperty("patch").TryGetProperty("requestBody", out _));
                Assert.False(paths.GetProperty("/api/nearfix/service-categories").GetProperty("get").TryGetProperty("security", out _));

                var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(5),
                    SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256),
                    Claims = new Dictionary<string, object> { ["sub"] = "mapped-provider", ["role"] = "Customer" }
                });
                using var deniedRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/nearfix/bookings/{id:D}/completion");
                deniedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var denied = await client.SendAsync(deniedRequest);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.True(denied.Headers.CacheControl?.NoStore);
            }, builder =>
            {
                builder.UseEnvironment(environment);
                if (enabled)
                    builder.UseSetting("NearFix:DevelopmentApi:Enabled", "true");
                if (enabled && environment == "Development")
                {
                    builder.UseSetting(IssuerKey, issuer);
                    builder.UseSetting("Authentication:Jwt:Audience", audience);
                    builder.UseSetting("Authentication:Jwt:SigningKeySource", "RsaPublicKeyPemFile");
                    builder.UseSetting("Authentication:Jwt:SigningKeyPath", pem);
                    builder.ConfigureServices(services => services.AddSingleton<IBookingActorLookup, DevelopmentTestActorLookup>());
                }
            });
        }
        finally
        {
            File.Delete(pem);
        }
    }

    private sealed class DevelopmentTestActorLookup : IBookingActorLookup
    {
        public Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
            string issuer, string subject, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BookingActor>>(subject == "mapped-provider"
                ? [new BookingActor(Guid.NewGuid(), BookingActorRole.Provider)] : []);
    }

    private static void AssertDevelopmentOpenApi(JsonElement document, bool summaryEnabled)
    {
        var bearer = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("JWT", bearer.GetProperty("bearerFormat").GetString());
        Assert.False(document.TryGetProperty("security", out _));

        var paths = document.GetProperty("paths");
        var categories = paths.GetProperty("/api/nearfix/service-categories").GetProperty("get");
        Assert.False(categories.TryGetProperty("security", out _));
        Assert.Equal(summaryEnabled, paths.TryGetProperty("/api/nearfix/bookings/{bookingId}", out var summary));
        if (summaryEnabled)
        {
            var requirement = Assert.Single(summary.GetProperty("get").GetProperty("security").EnumerateArray());
            var scheme = Assert.Single(requirement.EnumerateObject());
            Assert.Equal("Bearer", scheme.Name);
            Assert.Empty(scheme.Value.EnumerateArray());
        }

        Assert.DoesNotContain(paths.EnumerateObject(), path =>
            path.Name.StartsWith("/api/nearfix/bookings", StringComparison.Ordinal)
            && path.Name != "/api/nearfix/bookings/{bookingId}");
    }

    private static async Task WithIsolatedStartupAsync(
        bool enableSummary, Func<WebApplicationFactory<Program>, Task> test, Action<IWebHostBuilder>? configure = null)
    {
        var contentRoot = Directory.CreateTempSubdirectory();
        var inheritedFlags = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Where(entry => IsIsolatedSetting((string)entry.Key))
            .ToArray();

        try
        {
            foreach (var entry in inheritedFlags)
                Environment.SetEnvironmentVariable((string)entry.Key, null);

            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(contentRoot.FullName);
                builder.UseEnvironment("Testing");
                OfflinePostgreSqlTestConfiguration.Configure(builder);
                if (enableSummary)
                    builder.UseSetting(EnabledKey, "true");
                configure?.Invoke(builder);
            });

            await test(factory);
        }
        finally
        {
            foreach (var entry in inheritedFlags)
                Environment.SetEnvironmentVariable((string)entry.Key, (string?)entry.Value);
            contentRoot.Delete();
        }
    }

    private static bool IsIsolatedSetting(string name)
    {
        var key = name.Replace("__", ":");
        return key.EndsWith(EnabledKey, StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("NearFix:DevelopmentApi:Enabled", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith(IssuerKey, StringComparison.OrdinalIgnoreCase);
    }
}

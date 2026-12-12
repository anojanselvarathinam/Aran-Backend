
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Controllers;
using Aran.Api.Services;
using Aran.Api.Middleware;
using Aran.Api.Modules.Assistant;
using System.Security.Cryptography;
using System.Threading.RateLimiting;

var setupAdminCommand = args.Length == 1 && string.Equals(args[0], "setup-admin", StringComparison.Ordinal);
var demoteAdminCommand = args.Length == 1 && string.Equals(args[0], "demote-admin", StringComparison.Ordinal);
var builder = WebApplication.CreateBuilder(setupAdminCommand || demoteAdminCommand ? Array.Empty<string>() : args);

// Keep runtime and design-time PostgreSQL configuration aliases aligned.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? builder.Configuration.GetConnectionString("Default")
    ?? builder.Configuration["SUPABASE_DB_CONNECTION"];

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection (or Default / SUPABASE_DB_CONNECTION) is missing from configuration.");
}

builder.Services.AddDbContext<AranDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddApiServices();
builder.Services.AddRescueLinkServices();
builder.Services.AddSingleton<IModuleAudit, LoggerModuleAudit>();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<IRescueLinkTestTokenIssuer, RescueLinkTestTokenIssuer>();
}
builder.Services.AddConfiguredCors(builder.Configuration);

// This explicit one-time terminal command exits before app construction, hosted services,
// OpenAPI, or web-server startup. Ordinary startup never bootstraps an Admin.
if (setupAdminCommand || demoteAdminCommand)
{
    await using var setupDb = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
        .UseNpgsql(connectionString).Options);
    var setupAudit = new AuditLogService(setupDb, TimeProvider.System);
    var exitCode = setupAdminCommand
        ? await InitialAdminSetupCommand.RunAsync(setupDb, new PasswordHashingService(), setupAudit, TimeProvider.System, connectionString)
        : await DemoteAdminCommand.RunAsync(setupDb, setupAudit, TimeProvider.System, connectionString);
    Environment.ExitCode = exitCode;
    return;
}

var jwtIssuer = builder.Configuration["Jwt:Issuer"];
var jwtAudience = builder.Configuration["Jwt:Audience"];
var jwtSigningKeySetting = builder.Configuration["Jwt:SigningKey"];

if (string.IsNullOrWhiteSpace(jwtIssuer))
{
    throw new InvalidOperationException("Required JWT configuration setting 'Jwt:Issuer' is missing.");
}

if (string.IsNullOrWhiteSpace(jwtAudience))
{
    throw new InvalidOperationException("Required JWT configuration setting 'Jwt:Audience' is missing.");
}

if (string.IsNullOrWhiteSpace(jwtSigningKeySetting))
{
    throw new InvalidOperationException("Required JWT configuration setting 'Jwt:SigningKey' is missing.");
}

byte[] jwtSigningKeyBytes;
try
{
    jwtSigningKeyBytes = Convert.FromBase64String(jwtSigningKeySetting);
}
catch (FormatException)
{
    throw new InvalidOperationException(
        "Jwt:SigningKey must be a canonical Base64 value containing at least 32 random bytes.");
}

if (jwtSigningKeyBytes.Length < 32 ||
    !string.Equals(
        Convert.ToBase64String(jwtSigningKeyBytes),
        jwtSigningKeySetting,
        StringComparison.Ordinal))
{
    CryptographicOperations.ZeroMemory(jwtSigningKeyBytes);
    throw new InvalidOperationException(
        "Jwt:SigningKey must be a canonical Base64 value containing at least 32 random bytes.");
}

var jwtSigningKey = new SymmetricSecurityKey(jwtSigningKeyBytes);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, GuestAuthenticationHandler>(GuestAuthenticationHandler.SchemeName, _ => { })
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                // Admin access must end at its declared expiry; keep existing skew for other clients.
                if (context.Principal?.HasClaim("role", "admin") == true && context.SecurityToken.ValidTo <= DateTime.UtcNow)
                {
                    context.Fail("The admin access token has expired.");
                    return;
                }
                var sessions = context.HttpContext.RequestServices.GetRequiredService<MobileSessionService>();
                if (context.Principal is null || !await sessions.ValidateAccessAsync(context.Principal, context.HttpContext.RequestAborted))
                    context.Fail("The session is no longer valid.");
            }
        };
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwtSigningKey,
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            RoleClaimType = "role",
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 }
        };
    });

builder.Services.AddSingleton<IAuthorizationHandler, RoleScopeAuthorizationHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("SharedAdmin", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("admin", "shared")));

    // RescueLink Admin uses the same persisted admin/session checks as SharedAdmin.
    options.AddPolicy("Admin", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("admin", "shared")));

    options.AddPolicy("SharedNormalUser", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("normal_user", "shared")));

    options.AddPolicy("NearFixServiceProvider", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("service_provider", "nearfix")));

    options.AddPolicy("RescueLinkDonor", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("donor", "rescuelink")));

    options.AddPolicy("RescueLinkVolunteer", policy =>
        policy.RequireAuthenticatedUser()
            .AddRequirements(new RoleScopeRequirement("volunteer", "rescuelink")));
});

var loginPermitLimit = builder.Configuration.GetValue("Authentication:LoginRateLimit:PermitLimit", 5);
var loginWindowSeconds = builder.Configuration.GetValue("Authentication:LoginRateLimit:WindowSeconds", 60);
builder.Services.AddRateLimiter(options =>
{
    LoginRateLimitConfiguration.AddLoginPolicy(options, loginPermitLimit, loginWindowSeconds);
    options.AddPolicy("registration", httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        var normalizedIp = remoteIp is null
            ? "unknown"
            : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();

        return RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: normalizedIp,
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("otp-request", httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        var normalizedIp = remoteIp is null
            ? "unknown"
            : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();

        return RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: normalizedIp,
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("otp-verify", httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        var normalizedIp = remoteIp is null ? "unknown" : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();
        return RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: normalizedIp,
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(5),
                SegmentsPerWindow = 5,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("admin-refresh", httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        var key = remoteIp is null ? "unknown" : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();
        return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 12, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6,
            QueueLimit = 0, AutoReplenishment = true
        });
    });

    options.AddPolicy("admin-activity", httpContext =>
    {
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        var key = remoteIp is null ? "unknown" : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();
        return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 20, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 4,
            QueueLimit = 0, AutoReplenishment = true
        });
    });

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        var policyName = context.HttpContext.GetEndpoint()?.Metadata
            .GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        var message = policyName switch
        {
            "login" => "Too many login attempts. Try again later.",
            "otp-request" => "Too many OTP requests. Try again later.",
            "otp-verify" => "Too many OTP verification attempts. Try again later.",
            "admin-refresh" => "Too many Admin token refresh attempts. Try again later.",
            "admin-activity" => "Too many Admin activity updates. Try again later.",
            _ => "Too many registration requests. Try again later."
        };
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message },
            cancellationToken);
    };
});

 // Add Controllers
builder.Services.AddControllers(options =>
{
    if (!builder.Environment.IsDevelopment())
    {
        options.Conventions.Add(new RemoveDevelopmentAuthTestEndpointConvention());
    }
});

// NearFix Service Registration
builder.Services.AddProviderServices();
builder.Services.AddServiceDiscoveryServices();

// NearFix / RescueLink chatbot Gemini proxy (offline fallback stays in the app)
builder.Services.AddAssistantServices();


// Enable OpenAPI documentation
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??=
            new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        };
        document.Components.SecuritySchemes["Guest"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "Authorization",
            Description = "Enter Guest followed by a space and the opaque sessionToken. Conversion uses Bearer mobile authentication and guestToken in the JSON body."
        };

        return Task.CompletedTask;
    });

    options.AddOperationTransformer((operation, context, _) =>
    {
        var endpointMetadata = context.Description.ActionDescriptor.EndpointMetadata;
        var requiresAuthorization = endpointMetadata
            .OfType<IAuthorizeData>()
            .Any();
        var allowsAnonymous = endpointMetadata
            .OfType<IAllowAnonymous>()
            .Any();

        if (requiresAuthorization && !allowsAnonymous)
        {
            operation.Security ??= new List<OpenApiSecurityRequirement>();
            var configuredSchemes = endpointMetadata
                .OfType<IAuthorizeData>()
                .SelectMany(data => (data.AuthenticationSchemes ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var documentedSchemes = new List<string>();
            if (configuredSchemes.Contains(JwtBearerDefaults.AuthenticationScheme))
                documentedSchemes.Add("Bearer");
            if (configuredSchemes.Contains(GuestAuthenticationHandler.SchemeName))
                documentedSchemes.Add("Guest");
            if (documentedSchemes.Count == 0)
                documentedSchemes.Add("Bearer");

            foreach (var scheme in documentedSchemes)
            {
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(scheme, context.Document)] = new List<string>()
                });
            }
        }

        return Task.CompletedTask;
    });
});

var app = builder.Build();
app.UseAranExceptionHandling();

// Test Supabase connection (Development only)
if (app.Environment.IsDevelopment())
{
    try
    {
        using var scope = app.Services.CreateScope();
        var options = scope.ServiceProvider
            .GetRequiredService<DbContextOptions<AranDbContext>>();

        // Suppress EF Core logs containing endpoint details for this probe only.
        var probeOptions = new DbContextOptionsBuilder<AranDbContext>(options)
            .UseLoggerFactory(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .Options;

        await using var db = new AranDbContext(probeOptions);
        await db.Database.OpenConnectionAsync();
        try
        {
            Console.WriteLine("Supabase Database Connected Successfully!");
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine("Supabase Database Connection Failed!");

        for (Exception? error = ex; error is not null; error = error.InnerException)
        {
            Console.WriteLine($"Exception type: {error.GetType().Name}");

            if (error is Npgsql.PostgresException postgresError)
            {
                Console.WriteLine($"PostgreSQL SqlState: {postgresError.SqlState}");
            }

            if (error is System.Net.Sockets.SocketException socketError)
            {
                Console.WriteLine($"SocketErrorCode: {socketError.SocketErrorCode}");
            }
        }
    }
}

// Enable Swagger UI only in Development
if (app.Environment.IsDevelopment())
{
    var smtpTestCooldownLock = new object();
    var smtpTestNextAllowedAt = DateTimeOffset.MinValue;

    app.MapPost("/api/health/smtp-test", async (
        IEmailSender emailSender,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        var recipientEmail = configuration["Email:TestRecipient"] ?? configuration["Smtp:Username"];
        if (string.IsNullOrWhiteSpace(recipientEmail))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "SMTP test email could not be sent.");
        }

        var now = DateTimeOffset.UtcNow;
        lock (smtpTestCooldownLock)
        {
            if (now < smtpTestNextAllowedAt)
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            smtpTestNextAllowedAt = now.AddSeconds(30);
        }

        try
        {
            await emailSender.SendEmailAsync(
                recipientEmail,
                "Aran SMTP Test",
                "Gmail SMTP integration test from Team Olympus.",
                cancellationToken);

            return Results.Ok(new { message = "SMTP test email sent." });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "SMTP test email could not be sent.");
        }
    })
    .RequireAuthorization("SharedAdmin")
    .WithName("SmtpTest")
    .WithTags("Health")
    .WithSummary("Send a development SMTP test email to the configured SMTP account.")
    .Produces(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status429TooManyRequests)
    .Produces(StatusCodes.Status500InternalServerError);

    // Generate OpenAPI JSON
    app.MapOpenApi();

    // Enable Swagger UI
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint(
            "/openapi/v1.json",
            "Aran Backend API v1"
        );
    });
}

// Endpoint-specific rate limiting requires routing to select the policy first.
app.UseRouting();
app.UseCors(CorsConfiguration.PolicyName);
// CORS preflight is answered before redirection; actual HTTP requests still redirect.
app.UseHttpsRedirection();
app.UseRateLimiter();

app.UseAuthentication();

// Authorization
app.UseAuthorization();

// Map API Controllers
app.MapControllers();

// Start Application
app.Run();

public partial class Program;

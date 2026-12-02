using System.Security.Claims;
using System.Text;
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Middleware;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Add Controllers
builder.Services.AddControllers();
builder.Services.AddAranPersistence(builder.Configuration);
var jwtSigningKey = builder.Configuration["Authentication:JwtSigningKey"];
if (string.IsNullOrWhiteSpace(jwtSigningKey) || Encoding.UTF8.GetByteCount(jwtSigningKey) < 32)
    throw new InvalidOperationException("Configure Authentication:JwtSigningKey with at least 32 bytes.");

var jwtIssuer = builder.Configuration["Authentication:Issuer"];
var jwtAudience = builder.Configuration["Authentication:Audience"];
// Production requires explicit issuer/audience from the shared identity provider.
// Development/test may omit them so local HS256 tokens remain usable.
if (builder.Environment.IsProduction())
{
    if (string.IsNullOrWhiteSpace(jwtIssuer) || string.IsNullOrWhiteSpace(jwtAudience))
        throw new InvalidOperationException(
            "Production requires Authentication:Issuer and Authentication:Audience from the shared identity integration.");
}

var requireIssuer = !string.IsNullOrWhiteSpace(jwtIssuer);
var requireAudience = !string.IsNullOrWhiteSpace(jwtAudience);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSigningKey)),
        ValidateIssuer = requireIssuer,
        ValidIssuer = jwtIssuer,
        ValidateAudience = requireAudience,
        ValidAudience = jwtAudience,
        ValidateLifetime = true,
        RoleClaimType = ClaimTypes.Role,
        NameClaimType = ClaimTypes.NameIdentifier,
        ClockSkew = TimeSpan.FromSeconds(30)
    };
});
builder.Services.AddAuthorization(options => options.AddPolicy("Admin", policy => policy.RequireAuthenticatedUser().RequireRole("Admin")));
builder.Services.AddSingleton<IModuleAudit, LoggerModuleAudit>();

// Enable OpenAPI documentation with JWT bearer metadata
builder.Services.AddAranOpenApi();

var app = builder.Build();

app.UseAranExceptionHandling();

// Enable Swagger UI only in Development
if (app.Environment.IsDevelopment())
{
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

// HTTPS Redirection
app.UseHttpsRedirection();

// Authorization
app.UseAuthentication();
app.UseAuthorization();

// Map API Controllers
app.MapControllers();

// Start Application
app.Run();

public partial class Program;

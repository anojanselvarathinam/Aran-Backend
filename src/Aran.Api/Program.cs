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
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSigningKey)),
        ValidateIssuer = !string.IsNullOrWhiteSpace(builder.Configuration["Authentication:Issuer"]),
        ValidIssuer = builder.Configuration["Authentication:Issuer"],
        ValidateAudience = !string.IsNullOrWhiteSpace(builder.Configuration["Authentication:Audience"]),
        ValidAudience = builder.Configuration["Authentication:Audience"],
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

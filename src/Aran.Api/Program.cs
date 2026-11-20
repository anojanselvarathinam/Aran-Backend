using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;
var builder = WebApplication.CreateBuilder(args);

// Add Controllers
builder.Services.AddControllers();

// Enable OpenAPI documentation
builder.Services.AddOpenApi();
var connectionString = builder.Configuration.GetConnectionString("AranDb")
    ?? throw new InvalidOperationException("ConnectionStrings:AranDb is missing.");

builder.Services.AddDbContext<AranDbContext>(options =>
    options.UseSqlServer(connectionString));
var bookingSummaryEnabled = builder.AddNearFixBookingSummary();
var app = builder.Build();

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

// Authentication and authorization
if (bookingSummaryEnabled)
    app.UseAuthentication();
app.UseAuthorization();

// Map API Controllers
app.MapControllers();
app.MapNearFixServiceCategories();
if (bookingSummaryEnabled)
    app.MapNearFixBookingSummary();

// Start Application
app.Run();

internal partial class Program { }

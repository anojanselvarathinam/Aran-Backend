
using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Supabase PostgreSQL Connection
var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "DefaultConnection is missing from configuration.");
}

builder.Services.AddDbContext<AranDbContext>(options =>
    options.UseNpgsql(connectionString));

// Add Controllers
builder.Services.AddControllers();
builder.Services.AddProviderServices();
builder.Services.AddServiceDiscoveryServices();

// Enable OpenAPI documentation
builder.Services.AddOpenApi();

var app = builder.Build();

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
app.UseAuthorization();

// Map API Controllers
app.MapControllers();

// Start Application
app.Run();

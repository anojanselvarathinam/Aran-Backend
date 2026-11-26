using Aran.Api.Configuration;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Controllers;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
var builder = WebApplication.CreateBuilder(args);

// Add Controllers
builder.Services.AddControllers();

// Enable OpenAPI documentation
builder.Services.AddOpenApi(options =>
{
    if (!builder.Environment.IsDevelopment())
        return;

    const string bearer = JwtBearerDefaults.AuthenticationScheme;
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[bearer] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        };
        return Task.CompletedTask;
    });

    options.AddOperationTransformer(async (operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any())
            return;

        if (metadata.OfType<NearFixDevelopmentStartup.QueryFields>().LastOrDefault() is { } fields)
        {
            operation.Parameters ??= [];
            foreach (var name in fields.Names)
            {
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = name,
                    In = ParameterLocation.Query,
                    Schema = new OpenApiSchema
                    {
                        Type = name == "limit" ? JsonSchemaType.Integer : JsonSchemaType.String,
                        Format = name switch { "categoryId" => "uuid", "fromUtc" or "toUtc" => "date-time", _ => null }
                    }
                });
            }
        }

        var authorizationData = metadata.OfType<IAuthorizeData>().ToArray();
        var policies = metadata.OfType<AuthorizationPolicy>().ToArray();
        if (authorizationData.Length == 0 && policies.Length == 0)
            return;

        var policyProvider = context.ApplicationServices.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizationData, policies);
        if (policy is null)
            return;

        var schemes = context.ApplicationServices.GetRequiredService<IAuthenticationSchemeProvider>();
        var usesBearer = policy.AuthenticationSchemes.Count > 0
            ? policy.AuthenticationSchemes.Contains(bearer)
            : (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name == bearer;
        if (usesBearer)
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(bearer, context.Document)] = []
            });
        }
    });
});
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing.");

builder.Services.AddDbContext<AranDbContext, PostgreSqlAranDbContext>(options =>
    options.UseNpgsql(connectionString));
var bookingSummaryEnabled = builder.AddNearFixBookingSummary();
var developmentApiEnabled = NearFixDevelopmentStartup.IsEnabled(builder);
if (developmentApiEnabled)
{
    if (!bookingSummaryEnabled)
        builder.AddNearFixBookingAuthentication();
    builder.Services.AddNearFixDevelopmentServices();
}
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
if (bookingSummaryEnabled || developmentApiEnabled)
    app.UseAuthentication();
app.UseAuthorization();

// Map API Controllers
app.MapControllers();
var serviceCategories = app.MapNearFixServiceCategories();
if (developmentApiEnabled)
{
    serviceCategories.Produces<ServiceCategoryListItem[]>();
    app.MapNearFixDevelopmentApi();
}
else if (bookingSummaryEnabled)
    app.MapNearFixBookingSummary();

// Start Application
app.Run();

internal partial class Program { }

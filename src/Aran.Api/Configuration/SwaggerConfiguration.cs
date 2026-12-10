using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Aran.Api.Configuration;

public static class SwaggerConfiguration
{
    public static IServiceCollection AddAranOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "ARAN Backend — RescueLink",
                    Version = "v1",
                    Description = "RescueLink disaster, shelter, relief and admin reporting APIs. JSON enums are numeric unless noted. SOS and donations/deliveries reports return 501 until schemas are integrated."
                };

                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "JWT with sub/NameIdentifier and optional Admin role claim."
                };

                document.Security ??= [];
                document.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("Bearer")] = []
                });

                return Task.CompletedTask;
            });
        });

        return services;
    }
}

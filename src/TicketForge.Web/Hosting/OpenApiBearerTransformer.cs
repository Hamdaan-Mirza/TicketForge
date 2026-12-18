using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace TicketForge.Web.Hosting;

/// <summary>Documents JWT bearer authentication so the API reference can send tokens.</summary>
internal sealed class OpenApiBearerTransformer : IOpenApiDocumentTransformer
{
    private const string SchemeName = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "TicketForge API";
        document.Info.Description =
            "Real-time event ticketing. Get a token from POST /api/v1/auth/token, then send it as 'Authorization: Bearer <token>'.";

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "JWT access token from POST /api/v1/auth/token",
        };

        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SchemeName, document)] = [],
        });

        return Task.CompletedTask;
    }
}

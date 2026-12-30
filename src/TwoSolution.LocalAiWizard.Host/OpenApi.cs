using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>Two OpenAPI documents - the service API and the Source Protocol v1 - with the Bearer scheme (so "Authorize"
/// works in Swagger UI), served at /openapi/{name}.json and shown at /swagger.</summary>
internal static class OpenApiSetup
{
    public const string ServiceDoc = "v1", ProtocolDoc = "source-protocol";

    public static void Add(IServiceCollection services)
    {
        services.AddOpenApi(ServiceDoc, o =>
        {
            o.ShouldInclude = d => d.GroupName == ServiceDoc || (d.RelativePath?.StartsWith("health", StringComparison.Ordinal) ?? false);
            o.AddDocumentTransformer((doc, _, _) =>
            {
                doc.Info = new OpenApiInfo
                {
                    Title = "LocalAI-Wizard API v1",
                    Version = Startup.Version,
                    Description = "LocalAI-Wizard - a project by 2Solution GmbH. Finds the right local AI language model for each machine and use case, "
                                + "explains the choice and switches safely. Works with LocalAI; not affiliated with the LocalAI project. "
                                + "Every route under /api/v1 needs the API key as Bearer token.",
                    License = new OpenApiLicense { Name = "Apache-2.0", Url = new Uri("https://www.apache.org/licenses/LICENSE-2.0") },
                };
                return Bearer(doc);
            });
        });
        services.AddOpenApi(ProtocolDoc, o =>
        {
            o.ShouldInclude = d => d.GroupName == ProtocolDoc;
            o.AddDocumentTransformer((doc, _, _) =>
            {
                doc.Info = new OpenApiInfo
                {
                    Title = "LocalAI-Wizard Source Protocol v1",
                    Version = "1",
                    Description = "The contract every source fulfils (manifest + one document per kind; benchmark results in the Every Eval Ever schema). "
                                + "The built-in connectors are served here under /sources/{id}/...; an external source offers the same documents "
                                + "at its own base URL, also as static files (manifest.json, results.json, ...). JSON Schemas: /spec/schemas/.",
                };
                return Bearer(doc);
            });
        });
    }

    static Task Bearer(OpenApiDocument doc)
    {
        doc.Components ??= new OpenApiComponents();
        doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        doc.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "The API key (Api:Key / LOCALAI_WIZARD_API_KEY)",
        };
        doc.Security ??= [];
        doc.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", doc)] = [] });
        return Task.CompletedTask;
    }

    public static void UseSwaggerUi(IApplicationBuilder app)
        => app.UseSwaggerUI(o =>
        {
            o.RoutePrefix = "swagger";
            o.DocumentTitle = "LocalAI-Wizard";
            // the project icon as favicon and in the top bar (served from /assets, see Startup)
            o.HeadContent = """
                <link rel="icon" type="image/svg+xml" href="/assets/localai-wizard-icon.svg">
                <style>.swagger-ui .topbar-wrapper a { content: url(/assets/localai-wizard-icon.svg); height: 40px; max-width: 40px; }</style>
                """;
            o.SwaggerEndpoint($"/openapi/{ServiceDoc}.json", "LocalAI-Wizard API v1");
            o.SwaggerEndpoint($"/openapi/{ProtocolDoc}.json", "Source Protocol v1");
        });
}

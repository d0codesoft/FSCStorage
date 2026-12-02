// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace SCP.StorageFSC.Security
{
    /// <summary>Adds the API key security scheme used by the server to the generated OpenAPI document.</summary>
    public sealed class OpenApiSecurityDocumentTransformer : IOpenApiDocumentTransformer
    {
        /// <summary>Updates the OpenAPI document with the API credential declaration.</summary>
        /// <param name="document">OpenAPI document receiving the security scheme.</param>
        /// <param name="context">Framework context for the request or document being processed.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task TransformAsync(
            OpenApiDocument document,
            OpenApiDocumentTransformerContext context,
            CancellationToken cancellationToken)
        {
            var components = document.Components ??= new OpenApiComponents();
            var securitySchemes = components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();

            securitySchemes["ApiToken"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                Name = "X-Api-Key",
                In = ParameterLocation.Header,
                Description = "Tenant-bound API token for external machine API endpoints."
            };

            securitySchemes["CookieAuth"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                Name = "__Host-FscStorage",
                In = ParameterLocation.Cookie,
                Description = "HTTP-only cookie issued by /auth/login for Web UI API endpoints."
            };

            return Task.CompletedTask;
        }
    }
}

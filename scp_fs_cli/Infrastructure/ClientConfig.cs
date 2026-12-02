// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text.Json.Serialization;

namespace scp_fs_cli.Infrastructure
{
    /// <summary>Supplies the endpoint, credential and tenant identity for file client operations.</summary>
    /// <param name="ServiceUrl">Absolute HTTPS base address of the FSCStorage service.</param>
    /// <param name="ApiToken">Tenant API credential sent in an HTTPS request header.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    public sealed record ClientConfig(
        [property: JsonPropertyName("serviceUrl")] string ServiceUrl,
        [property: JsonPropertyName("apiToken")] string ApiToken,
        [property: JsonPropertyName("tenantId")] Guid TenantId);
}

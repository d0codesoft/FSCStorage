// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;

namespace Fsc.Client;

/// <summary>Builds HTTPS-only service endpoints and configures transport behavior shared by the command-line clients.</summary>
internal static class ClientTransportSecurity
{
    /// <summary>Validates the service address and adds a trailing slash for relative request paths.</summary>
    /// <param name="serviceUrl">Absolute HTTPS base address of the FSCStorage service.</param>
    /// <returns>Validated HTTPS URI suitable for resolving relative routes.</returns>
    /// <exception cref="System.ArgumentException">The address is not absolute HTTPS or contains credentials, a query or a fragment.</exception>
    public static Uri GetServiceUri(string serviceUrl)
    {
        if (!Uri.TryCreate(serviceUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("Service URL must use HTTPS and contain no credentials, query, or fragment.", nameof(serviceUrl));
        }

        return new Uri(uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/");
    }

    /// <summary>Creates a handler that decodes compressed responses and prevents redirects from replaying credentials.</summary>
    /// <returns>Configured handler that the caller can give to an HTTP client.</returns>
    public static HttpClientHandler CreateHandler() => new()
    {
        // Custom authentication headers and request bodies must never be replayed to redirect targets.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip
    };
}

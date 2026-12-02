using System.Net;

namespace Fsc.Client;

internal static class ClientTransportSecurity
{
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

    public static HttpClientHandler CreateHandler() => new()
    {
        // Custom authentication headers and request bodies must never be replayed to redirect targets.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip
    };
}

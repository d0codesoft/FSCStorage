// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;

namespace scp.filestorage.Common
{
    /// <summary>Collects the connection address and proxy-header context for request diagnostics.</summary>
    public static class ClientIpHelper
    {
        /// <summary>Reads the effective connection address after trusted forwarding middleware and normalizes IPv4-mapped IPv6 addresses.</summary>
        /// <param name="context">Current HTTP request, including connection metadata and proxy headers.</param>
        /// <returns>Effective address information and the header values available for diagnostics.</returns>
        public static ClientIpInfo GetClientIp(HttpContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            var remoteIp = context.Connection.RemoteIpAddress;
            var forwardedFor = context.Request.Headers["X-Forwarded-For"].ToString();
            var realIp = context.Request.Headers["X-Real-IP"].ToString();

            // ForwardedHeaders middleware processes explicitly trusted proxies before this helper.
            var clientIp = remoteIp;
            const string source = "RemoteIpAddress";

            // IPv4 mapped IPv6 ::ffff:1.2.3.4
            if (clientIp is not null && clientIp.IsIPv4MappedToIPv6)
            {
                clientIp = clientIp.MapToIPv4();
            }

            return new ClientIpInfo
            {
                IpAddress = clientIp,
                Ip = clientIp?.ToString() ?? string.Empty,
                IsLocal = clientIp is not null && IPAddress.IsLoopback(clientIp),
                IsIPv4 = clientIp?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork,
                IsIPv6 = clientIp?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6,
                Source = source,
                ForwardedForRaw = forwardedFor,
                RealIpRaw = realIp
            };
        }

    }

    /// <summary>Carries the effective client address and diagnostic header values for one request.</summary>
    public sealed class ClientIpInfo
    {
        /// <summary>Gets or sets the effective connection address after trusted forwarding, or null when unavailable.</summary>
        public IPAddress? IpAddress { get; init; }

        /// <summary>Gets or sets the text form of the effective address, or empty when unavailable.</summary>
        public string Ip { get; init; } = string.Empty;

        /// <summary>Gets or sets whether the effective address is a loopback address.</summary>
        public bool IsLocal { get; init; }

        /// <summary>Gets or sets whether the effective address uses the IPv4 address family.</summary>
        public bool IsIPv4 { get; init; }

        /// <summary>Gets or sets whether the effective address uses the IPv6 address family after mapped IPv4 normalization.</summary>
        public bool IsIPv6 { get; init; }

        /// <summary>Gets or sets the origin of the effective address used in diagnostics.</summary>
        public string Source { get; init; } = string.Empty;

        /// <summary>Gets or sets the forwarded-for header text present on the request for diagnostics.</summary>
        public string ForwardedForRaw { get; init; } = string.Empty;

        /// <summary>Gets or sets the real-IP header text present on the request for diagnostics.</summary>
        public string RealIpRaw { get; init; } = string.Empty;

        /// <summary>Formats the resolved address, address family, loopback classification and source.</summary>
        /// <returns>Diagnostic text describing the effective address.</returns>
        public override string ToString()
        {
            var type =
                IsIPv4 ? "IPv4" :
                IsIPv6 ? "IPv6" :
                "Unknown";

            var local = IsLocal ? "Local" : "Remote";

            return $"IP={Ip}, Type={type}, Scope={local}, Source={Source}";
        }
    }
}

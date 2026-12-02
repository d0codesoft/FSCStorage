// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// Stores the outcome and request context of a user authentication attempt.
    /// </summary>
    public sealed class UserAuthenticationAuditLog : EntityBase
    {
        /// <summary>
        /// Gets or sets the resolved account identifier, or null when the account is unknown.
        /// </summary>
        public Guid? UserId { get; set; }

        /// <summary>
        /// Gets or sets the resolved account name, or null when unavailable.
        /// </summary>
        public string? UserName { get; set; }

        /// <summary>
        /// Gets or sets the submitted sign-in identifier, or null for events without one.
        /// </summary>
        public string? Login { get; set; }

        /// <summary>
        /// Gets or sets the authentication operation category recorded for the attempt.
        /// </summary>
        public string EventType { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the authentication outcome's status name.
        /// </summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets whether the recorded authentication operation succeeded.
        /// </summary>
        public bool IsSuccess { get; set; }

        /// <summary>
        /// Gets or sets the reported failure reason, or null for a successful attempt.
        /// </summary>
        public string? FailureReason { get; set; }

        /// <summary>
        /// Gets or sets the resolved client IP address for the audited request.
        /// </summary>
        public string ClientIp { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets which header or connection property supplied the client IP address.
        /// </summary>
        public string IpSource { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the original X-Forwarded-For value, or null when absent.
        /// </summary>
        public string? ForwardedForRaw { get; set; }

        /// <summary>
        /// Gets or sets the original X-Real-IP value, or null when absent.
        /// </summary>
        public string? RealIpRaw { get; set; }

        /// <summary>
        /// Gets or sets the request path captured for the audited operation.
        /// </summary>
        public string RequestPath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the user-agent value captured for the audited request.
        /// </summary>
        public string? UserAgent { get; set; }

        /// <summary>
        /// Formats the authentication outcome and request metadata for application logs.
        /// </summary>
        /// <returns>A compact event summary that identifies the account by the best available identifier.</returns>
        public override string ToString()
        {
            var status = IsSuccess ? "Success" : "Failed";
            var user = UserName ?? UserId?.ToString() ?? Login ?? "Unknown";
            var failure = FailureReason ?? "None";

            return $"Event={EventType}, Status={status}, User={user}, IP={ClientIp}, Path={RequestPath}, Failure={failure}";
        }
    }
}

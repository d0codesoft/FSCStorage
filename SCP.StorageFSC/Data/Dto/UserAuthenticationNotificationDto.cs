// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Exposes the outcome and request context of a recorded authentication event.
    /// </summary>
    public sealed class UserAuthenticationNotificationDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the audit event.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the resolved account identifier, or null if unknown.
        /// </summary>
        public Guid? UserId { get; set; }
        /// <summary>
        /// Gets or sets the resolved account name, or null if unknown.
        /// </summary>
        public string? UserName { get; set; }
        /// <summary>
        /// Gets or sets the submitted sign-in identifier, when the event records one.
        /// </summary>
        public string? Login { get; set; }
        /// <summary>
        /// Gets or sets the kind of authentication operation audited.
        /// </summary>
        public string EventType { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the name of the authentication outcome.
        /// </summary>
        public string Status { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the audited authentication operation succeeded.
        /// </summary>
        public bool IsSuccess { get; set; }
        /// <summary>
        /// Gets or sets the failure explanation reported for a rejected attempt, when available.
        /// </summary>
        public string? FailureReason { get; set; }
        /// <summary>
        /// Gets or sets the resolved client IP address of the audited request.
        /// </summary>
        public string ClientIp { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the header or connection property used to determine the recorded IP address.
        /// </summary>
        public string IpSource { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the original X-Forwarded-For value, when present.
        /// </summary>
        public string? ForwardedForRaw { get; set; }
        /// <summary>
        /// Gets or sets the original X-Real-IP value, when present.
        /// </summary>
        public string? RealIpRaw { get; set; }
        /// <summary>
        /// Gets or sets the HTTP path used by the audited operation.
        /// </summary>
        public string RequestPath { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the client user-agent string, when recorded.
        /// </summary>
        public string? UserAgent { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when the audit result was recorded.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>
    /// Returns one page of authentication events with metadata needed to request other pages.
    /// </summary>
    public sealed class UserAuthenticationNotificationPageDto
    {
        /// <summary>
        /// Gets or sets the effective one-based page number.
        /// </summary>
        public int PageNumber { get; set; }
        /// <summary>
        /// Gets or sets the effective maximum number of events per page.
        /// </summary>
        public int PageSize { get; set; }
        /// <summary>
        /// Gets or sets the count of matching records across all pages.
        /// </summary>
        public int TotalCount { get; set; }
        /// <summary>
        /// Gets or sets the audit events included in this page.
        /// </summary>
        public IReadOnlyList<UserAuthenticationNotificationDto> Items { get; set; } = [];
    }
}
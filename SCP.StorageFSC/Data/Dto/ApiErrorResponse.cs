// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Carries an API failure and the request identifier used to correlate it with logs.
    /// </summary>
    public sealed class ApiErrorResponse
    {
        /// <summary>
        /// Gets or initializes the operation success flag, which the error factory sets to false.
        /// </summary>
        public bool Success { get; init; }
        /// <summary>
        /// Gets or initializes the machine-readable failure code.
        /// </summary>
        public string ErrorCode { get; init; } = string.Empty;
        /// <summary>
        /// Gets or initializes the client-facing explanation of the failure.
        /// </summary>
        public string Message { get; init; } = string.Empty;
        /// <summary>
        /// Gets or initializes the HTTP request trace identifier when available.
        /// </summary>
        public string? TraceId { get; init; }

        /// <summary>
        /// Creates an error payload correlated with the active HTTP request.
        /// </summary>
        /// <param name="httpContext">Request context providing the trace identifier.</param>
        /// <param name="errorCode">Machine-readable failure code.</param>
        /// <param name="message">Client-facing explanation of the failure.</param>
        /// <returns>An unsuccessful response with the supplied error and the request trace identifier.</returns>
        public static ApiErrorResponse Create(
            HttpContext httpContext,
            string errorCode,
            string message)
        {
            return new ApiErrorResponse
            {
                Success = false,
                ErrorCode = errorCode,
                Message = message,
                TraceId = httpContext.TraceIdentifier
            };
        }
    }
}

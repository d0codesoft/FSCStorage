// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;
using Fsc.Client;

namespace fsc_adm_cli.Services;

/// <summary>Represents an HTTP 429 transfer rejection with the server's retry metadata.</summary>
public sealed class TransferRejectedException : HttpRequestException
{
    /// <summary>Initializes a new instance of the TransferRejectedException class.</summary>
    /// <param name="message">Operation context included in an error message.</param>
    /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
    /// <param name="body">HTTP error response body to parse for the machine-readable code.</param>
    internal TransferRejectedException(string message, HttpResponseMessage response, string body)
        : base($"{message}. HTTP 429 TooManyRequests. {body}", null, HttpStatusCode.TooManyRequests)
    {
        RetryAfter = TransferRetry.RetryAfter(response);
        ErrorCode = TransferRetry.ErrorCode(body);
    }

    /// <summary>Gets the delay requested by the server, when supplied.</summary>
    public TimeSpan? RetryAfter { get; }
    /// <summary>Gets the machine-readable server error code, when present.</summary>
    public string? ErrorCode { get; }
}


// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Services;
using scp.filestorage.Common;

namespace SCP.StorageFSC.Security
{
    /// <summary>Translates application exceptions to API error responses and aborts requests when the response can no longer be replaced.</summary>
    public sealed class ExceptionHandlingMiddleware
    {
        /// <summary>Downstream request delegate wrapped by exception handling.</summary>
        private readonly RequestDelegate _next;
        /// <summary>Logger used for handled request failures and response state diagnostics.</summary>
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        /// <summary>Initializes a new instance of the ExceptionHandlingMiddleware class.</summary>
        /// <param name="next">Downstream request delegate invoked by the middleware.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        public ExceptionHandlingMiddleware(
            RequestDelegate next,
            ILogger<ExceptionHandlingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        /// <summary>Runs the downstream pipeline and handles failures according to their status and response state.</summary>
        /// <param name="context">Framework context for the request or document being processed.</param>
        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                TransferHttpMetricsMiddleware.MarkError(context, "Cancelled");
                _logger.LogInformation("Request was cancelled by the client.");
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = 499;
                }
            }
            catch (TransferLimitExceededException ex)
            {
                var direction = ex.Direction == TransferDirection.Upload ? "Upload" : "Download";
                var code = ex.Reason == "concurrency" ? direction + "ConcurrencyLimitExceeded" : direction + "CapacityExceeded";
                await WriteProblemDetailsAsync(context, StatusCodes.Status429TooManyRequests, code, "Transfer capacity is occupied. Try again later.");
            }
            catch (StreamingMultipartException ex)
            {
                await WriteProblemDetailsAsync(context, ex.StatusCode, ex.StatusCode == 413 ? "FileTooLarge" : "ValidationError", ex.Message);
            }
            catch (TenantAccessDeniedException ex)
            {
                _logger.LogWarning(ex, "Tenant access denied for request {Method} {Path}.", context.Request.Method, context.Request.Path);
                await WriteProblemDetailsAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "AccessDenied",
                    ex.Message);
            }
            catch (RepositoryException ex)
            {
                _logger.LogError(ex, "Repository operation failed for request {Method} {Path}.", context.Request.Method, context.Request.Path);
                await WriteProblemDetailsAsync(
                    context,
                    StatusCodes.Status500InternalServerError,
                    "DatabaseFailed",
                    "An internal data access error occurred.");
            }
            catch (BadHttpRequestException ex)
            {
                await WriteProblemDetailsAsync(context, ex.StatusCode, "InvalidRequest", "The request body is invalid or exceeds its size limit.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception for request {Method} {Path}.", context.Request.Method, context.Request.Path);
                await WriteProblemDetailsAsync(
                    context,
                    StatusCodes.Status500InternalServerError,
                    "StorageFailed",
                    "An unexpected error occurred.");
            }
        }

        /// <summary>Writes the selected HTTP status and structured error payload to the current response.</summary>
        /// <param name="context">Framework context for the request or document being processed.</param>
        /// <param name="statusCode">HTTP response status used to classify the failure.</param>
        /// <param name="errorCode">Stable client-visible error code stored in the response envelope.</param>
        /// <param name="message">Operation context included in an error message.</param>
        private static async Task WriteProblemDetailsAsync(
            HttpContext context,
            int statusCode,
            string errorCode,
            string message)
        {
            TransferHttpMetricsMiddleware.MarkError(context, errorCode);
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            context.Response.Clear();
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json";

            await context.Response.WriteAsJsonAsync(
                ApiErrorResponse.Create(context, errorCode, message),
                cancellationToken: context.RequestAborted);
        }
    }
}

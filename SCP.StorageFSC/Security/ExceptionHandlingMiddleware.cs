using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Services;
using scp.filestorage.Common;

namespace SCP.StorageFSC.Security
{
    public sealed class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        public ExceptionHandlingMiddleware(
            RequestDelegate next,
            ILogger<ExceptionHandlingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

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

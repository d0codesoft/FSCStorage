// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;

namespace SCP.StorageFSC.Services
{
    /// <summary>
    /// Persists request and tenant metadata for API authentication audit events.
    /// </summary>
    public sealed class ApiAuthenticationAuditService : IApiAuthenticationAuditService
    {
        /// <summary>
        /// Repository that inserts API connection audit records.
        /// </summary>
        private readonly IApiTokenConnectionLogRepository _connectionLogRepository;
        /// <summary>
        /// Repository used to resolve tenant names and identifiers for audit records.
        /// </summary>
        private readonly ITenantRepository _tenantRepository;
        /// <summary>
        /// Logger used to surface audit persistence failures and outcomes.
        /// </summary>
        private readonly ILogger<ApiAuthenticationAuditService> _logger;

        /// <summary>
        /// Initializes a new instance of the API authentication audit service.
        /// </summary>
        /// <param name="connectionLogRepository">Repository that persists connection audit records.</param>
        /// <param name="tenantRepository">Repository used to look up the audited tenant.</param>
        /// <param name="logger">Logger used to report audit outcomes and persistence failures.</param>
        public ApiAuthenticationAuditService(
            IApiTokenConnectionLogRepository connectionLogRepository,
            ITenantRepository tenantRepository,
            ILogger<ApiAuthenticationAuditService> logger)
        {
            _connectionLogRepository = connectionLogRepository;
            _tenantRepository = tenantRepository;
            _logger = logger;
        }

        /// <inheritdoc />
        public Task LogSuccessAsync(HttpContext context, ApiTokenValidationResult result, CancellationToken cancellationToken = default)
        {
            return WriteLogAsync(context, result, isSuccess: true, errorMessage: null, cancellationToken);
        }

        /// <inheritdoc />
        public Task LogFailureAsync(HttpContext context, string errorMessage, CancellationToken cancellationToken = default)
        {
            return WriteLogAsync(context, null, isSuccess: false, errorMessage, cancellationToken);
        }

        /// <inheritdoc />
        public Task LogForbiddenAsync(HttpContext context, CancellationToken cancellationToken = default)
        {
            return WriteLogAsync(context, null, isSuccess: false, errorMessage: "Forbidden", cancellationToken);
        }

        /// <summary>
        /// Builds and persists a connection audit record with request metadata. Logs audit failures without interrupting the request.
        /// </summary>
        /// <param name="context">Request whose connection details are recorded.</param>
        /// <param name="result">Validated token details, or null when unavailable.</param>
        /// <param name="isSuccess">Whether the authenticated operation succeeded.</param>
        /// <param name="errorMessage">Failure reason, or null when the attempt succeeded.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private async Task WriteLogAsync(
            HttpContext context,
            ApiTokenValidationResult? result,
            bool isSuccess,
            string? errorMessage,
            CancellationToken cancellationToken)
        {
            try
            {
                var ipInfo = ClientIpHelper.GetClientIp(context);
                var tenant = await ResolveTenantAsync(context, result, cancellationToken);

                var log = new ApiTokenConnectionLog
                {
                    CreatedUtc = DateTime.UtcNow,
                    ApiTokenId = result?.TokenId,
                    TokenName = result?.Name ?? string.Empty,
                    TenantId = tenant?.Id ?? result?.TenantId,
                    ExternalTenantId = tenant?.ExternalTenantId,
                    TenantName = tenant?.Name ?? string.Empty,
                    IsSuccess = isSuccess,
                    ErrorMessage = errorMessage,
                    IsAdmin = result?.IsAdmin ?? false,
                    ClientIp = ipInfo.Ip,
                    IpSource = ipInfo.Source,
                    ForwardedForRaw = string.IsNullOrWhiteSpace(ipInfo.ForwardedForRaw) ? null : ipInfo.ForwardedForRaw,
                    RealIpRaw = string.IsNullOrWhiteSpace(ipInfo.RealIpRaw) ? null : ipInfo.RealIpRaw,
                    RequestPath = context.Request.Path.Value ?? string.Empty,
                    UserAgent = context.Request.Headers.UserAgent.ToString()
                };

                await _connectionLogRepository.InsertAsync(log, cancellationToken);
                _logger.LogInformation("API authentication: " + log);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to write API authentication audit log.");
            }
        }

        /// <summary>
        /// Resolves the token-bound tenant first and uses the request tenant header for unbound or unknown tokens.
        /// </summary>
        /// <param name="context">Request whose X-Tenant-Id header may supply the public tenant identifier.</param>
        /// <param name="result">Validated token details, or null when unavailable.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Tenant metadata when the lookup succeeds, or null when no tenant can be resolved.</returns>
        private async Task<Tenant?> ResolveTenantAsync(
            HttpContext context,
            ApiTokenValidationResult? result,
            CancellationToken cancellationToken)
        {
            if (result?.TenantId.HasValue == true)
            {
                return await _tenantRepository.GetByIdAsync(result.TenantId.Value, cancellationToken);
            }

            var tenantHeader = context.Request.Headers["X-Tenant-Id"].FirstOrDefault();
            if (Guid.TryParse(tenantHeader, out var tenantGuid))
            {
                return await _tenantRepository.GetByGuidAsync(tenantGuid, cancellationToken);
            }

            return null;
        }
    }
}

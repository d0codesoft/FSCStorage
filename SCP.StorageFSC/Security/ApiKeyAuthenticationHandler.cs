// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace scp.filestorage.Security
{
    /// <summary>
    /// Authenticates API token requests, constructs their claims principals, and writes JSON authorization errors.
    /// </summary>
    public sealed class ApiKeyAuthenticationHandler
    : AuthenticationHandler<ApiKeyAuthenticationOptions>
    {
        /// <summary>
        /// Validator that resolves the presented credential to token identity and scopes.
        /// </summary>
        private readonly IApiTokenService _apiTokenService;
        /// <summary>
        /// Recorder for token validation outcomes and authorization denials.
        /// </summary>
        private readonly IApiAuthenticationAuditService _apiAuthenticationAuditService;

        /// <summary>
        /// Initializes a new instance of the API key authentication handler.
        /// </summary>
        /// <param name="options">Monitor of the configured authentication scheme and token header.</param>
        /// <param name="logger">Factory used by the framework to log authentication activity.</param>
        /// <param name="encoder">URL encoder required by the authentication handler base class.</param>
        /// <param name="apiTokenService">Validator for presented token credentials.</param>
        /// <param name="apiAuthenticationAuditService">Recorder for authentication and authorization outcomes.</param>
        public ApiKeyAuthenticationHandler(
            IOptionsMonitor<ApiKeyAuthenticationOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder,
            IApiTokenService apiTokenService,
            IApiAuthenticationAuditService apiAuthenticationAuditService)
            : base(options, logger, encoder)
        {
            _apiTokenService = apiTokenService;
            _apiAuthenticationAuditService = apiAuthenticationAuditService;
        }

        /// <summary>
        /// Validates the first credential in the configured request header and builds claims for a valid token.
        /// </summary>
        /// <returns>An authentication ticket on success, a failure for a rejected token, or no result when the header supplies no credential.</returns>
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Options.HeaderName, out var headerValues))
                return AuthenticateResult.NoResult();

            var token = headerValues.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token))
                return AuthenticateResult.NoResult();

            var result = await _apiTokenService.ValidateAsync(token, Context.RequestAborted);
            if (result is null || !result.Success)
            {
                await _apiAuthenticationAuditService.LogFailureAsync(Context, "Invalid API token.", Context.RequestAborted);
                return AuthenticateResult.Fail("Invalid API token.");
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, result.TokenId.ToString()),
                new(ClaimTypes.Name, result.Name),
                new("auth_type", AuthType.ApiToken)
            };

            if (result.TenantId.HasValue)
            {
                claims.Add(new Claim("tenant_id", result.TenantId.Value.ToString()));
            }

            foreach (var role in result.Roles)
                claims.Add(new Claim(ClaimTypes.Role, role));

            foreach (var scope in result.Scopes)
                claims.Add(new Claim("scope", scope));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);

            await _apiAuthenticationAuditService.LogSuccessAsync(Context, result, Context.RequestAborted);

            return AuthenticateResult.Success(ticket);
        }

        /// <summary>
        /// Writes the JSON 401 response for a missing or invalid token.
        /// </summary>
        /// <param name="properties">Authentication challenge properties supplied by the framework.</param>
        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.ContentType = "application/json";
            return Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                Context,
                "Unauthorized",
                "API token is missing or invalid."));
        }

        /// <summary>
        /// Records the authorization denial and writes a JSON 403 response.
        /// </summary>
        /// <param name="properties">Authentication forbid properties supplied by the framework.</param>
        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            _ = _apiAuthenticationAuditService.LogForbiddenAsync(Context, Context.RequestAborted);
            Response.StatusCode = StatusCodes.Status403Forbidden;
            Response.ContentType = "application/json";
            return Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                Context,
                "AccessDenied",
                "Insufficient permissions."));
        }
    }
}

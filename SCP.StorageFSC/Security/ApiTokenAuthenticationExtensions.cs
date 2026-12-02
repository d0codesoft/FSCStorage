// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Security;
using Microsoft.AspNetCore.Authentication.Cookies;
using SCP.StorageFSC.Data.Dto;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Data.Models;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;

namespace SCP.StorageFSC.Security
{
    /// <summary>Registers the server's API token and web cookie schemes and the access policies built on them.</summary>
    public static class ApiTokenAuthenticationExtensions
    {
        /// <summary>Scheme name used to authenticate API credentials.</summary>
        public const string ApiKeyScheme = "ApiKey";
        /// <summary>Scheme name used to authenticate signed-in web accounts.</summary>
        public const string CookieScheme = "FscCookie";
        /// <summary>Policy requiring an authenticated API-token principal.</summary>
        public const string ApiTokenOnlyPolicy = "ApiTokenOnly";
        /// <summary>Policy requiring an authenticated account through the web cookie scheme.</summary>
        public const string WebUserOnlyPolicy = "WebUserOnly";
        /// <summary>Policy requiring the Admin role in the web cookie scheme.</summary>
        public const string AdminOnlyPolicy = "AdminOnly";

        /// <summary>Configures authentication handlers and the policy boundaries for credentials and file scopes.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <returns>Service collection with authentication schemes and authorization policies registered.</returns>
        public static IServiceCollection AddApiTokenAuthentication(this IServiceCollection services)
        {
            services
                .AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = ApiKeyScheme;
                    options.DefaultChallengeScheme = ApiKeyScheme;
                })
                .AddCookie(CookieScheme, options =>
                {
                    options.Cookie.Name = "__Host-FscStorage";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SameSite = SameSiteMode.Strict;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    options.SlidingExpiration = true;
                    options.Events = new CookieAuthenticationEvents
                    {
                        OnValidatePrincipal = ValidateCookiePrincipalAsync,
                        OnRedirectToLogin = context => WriteCookieChallengeAsync(context.HttpContext),
                        OnRedirectToAccessDenied = context => WriteCookieForbiddenAsync(context.HttpContext)
                    };
                })
                .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyScheme, options =>
                {
                    options.HeaderName = "X-Api-Key";
                    options.SchemeName = ApiKeyScheme;
                });

            services.AddAuthorization(options =>
            {
                options.AddPolicy(ApiTokenOnlyPolicy, policy =>
                    policy.AddAuthenticationSchemes(ApiKeyScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("auth_type", AuthType.ApiToken));

                options.AddPolicy(WebUserOnlyPolicy, policy =>
                    policy.AddAuthenticationSchemes(CookieScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("auth_type", AuthType.WebApp));

                options.AddPolicy(AdminOnlyPolicy, policy =>
                    policy.AddAuthenticationSchemes(CookieScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("auth_type", AuthType.WebApp)
                          .RequireRole("Admin"));

                options.AddPolicy("FilesRead", policy =>
                    policy.AddAuthenticationSchemes(ApiKeyScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("scope", "files.read"));

                options.AddPolicy("FilesWrite", policy =>
                    policy.AddAuthenticationSchemes(ApiKeyScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("scope", "files.write"));

                options.AddPolicy("TenantOnly", policy =>
                    policy.AddAuthenticationSchemes(ApiKeyScheme)
                          .RequireAuthenticatedUser()
                          .RequireClaim("tenant_id"));
            });
            return services;
        }

        /// <summary>Adds middleware that resolves the authenticated tenant context.</summary>
        /// <param name="app">Application whose services or middleware pipeline receive the configuration.</param>
        /// <returns>Application pipeline with tenant resolution middleware registered.</returns>
        public static IApplicationBuilder UseApiTokenAuthentication(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ApiTokenAuthenticationMiddleware>();
        }

        /// <summary>Revalidates the request origin and the issued cookie's principal against current account state.</summary>
        /// <param name="context">Framework context for the request or document being processed.</param>
        private static async Task ValidateCookiePrincipalAsync(CookieValidatePrincipalContext context)
        {
            if (!SameOriginRequestAttribute.IsAllowed(context.HttpContext.Request))
            {
                context.RejectPrincipal();
                return;
            }

            var principal = context.Principal;
            if (!Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                context.RejectPrincipal();
                return;
            }

            var users = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
            var user = await users.GetByIdAsync(userId, context.HttpContext.RequestAborted);
            if (user is null || !user.IsActive ||
                (user.IsLocked && (user.LockedUntilUtc is null || user.LockedUntilUtc > DateTime.UtcNow)) ||
                user.MustChangePassword || user.PasswordExpiresUtc <= DateTime.UtcNow ||
                string.IsNullOrEmpty(user.SecurityStamp) ||
                !string.Equals(user.SecurityStamp, principal!.FindFirstValue("security_stamp"), StringComparison.Ordinal))
            {
                context.RejectPrincipal();
                return;
            }

            var userRoles = context.HttpContext.RequestServices.GetRequiredService<IUserRoleRepository>();
            var roles = await userRoles.GetRolesByUserIdAsync(userId, context.HttpContext.RequestAborted);
            var allowedRoles = roles.Select(role => role.Name).ToHashSet(StringComparer.Ordinal);
            if (roles.Any(role => string.Equals(role.Name, SystemRoles.Administrator, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(role.Name, "Admin", StringComparison.OrdinalIgnoreCase)))
                allowedRoles.Add("Admin");

            if (!allowedRoles.SetEquals(principal!.FindAll(ClaimTypes.Role).Select(claim => claim.Value)))
                context.RejectPrincipal();
        }

        /// <summary>Writes an unauthorized API response for a missing or invalid cookie session.</summary>
        /// <param name="context">Framework context for the request or document being processed.</param>
        private static Task WriteCookieChallengeAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                context,
                "Unauthorized",
                "Cookie authentication is required."));
        }

        /// <summary>Writes a forbidden API response for an authenticated browser without permission.</summary>
        /// <param name="context">Framework context for the request or document being processed.</param>
        private static Task WriteCookieForbiddenAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                context,
                "AccessDenied",
                "The current principal is not allowed to access this resource."));
        }
    }
}

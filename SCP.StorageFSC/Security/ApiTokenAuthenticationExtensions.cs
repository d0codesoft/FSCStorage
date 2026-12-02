using scp.filestorage.Security;
using Microsoft.AspNetCore.Authentication.Cookies;
using SCP.StorageFSC.Data.Dto;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Data.Models;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;

namespace SCP.StorageFSC.Security
{
    public static class ApiTokenAuthenticationExtensions
    {
        public const string ApiKeyScheme = "ApiKey";
        public const string CookieScheme = "FscCookie";
        public const string ApiTokenOnlyPolicy = "ApiTokenOnly";
        public const string WebUserOnlyPolicy = "WebUserOnly";
        public const string AdminOnlyPolicy = "AdminOnly";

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

        public static IApplicationBuilder UseApiTokenAuthentication(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ApiTokenAuthenticationMiddleware>();
        }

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

        private static Task WriteCookieChallengeAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                context,
                "Unauthorized",
                "Cookie authentication is required."));
        }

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

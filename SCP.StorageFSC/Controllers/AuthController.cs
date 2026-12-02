// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using scp.filestorage.Data.Models;
using scp.filestorage.Security;
using scp.filestorage.Services.Auth;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using System.Security.Claims;
using FscAuthenticationService = scp.filestorage.Services.Auth.IAuthenticationService;

namespace SCP.StorageFSC.Controllers
{
    /// <summary>Implements browser authentication, two-factor completion, session inspection and password changes.</summary>
    [ApiController]
    [Route("auth")]
    [SameOriginRequest]
    public sealed class AuthController : ControllerBase
    {
        /// <summary>Service that verifies account credentials and controls authentication state.</summary>
        private readonly FscAuthenticationService _authenticationService;
        /// <summary>Service that records or enriches authentication audit events.</summary>
        private readonly IUserAuthenticationAuditService _userAuthenticationAuditService;

        /// <summary>Initializes a new instance of the AuthController class.</summary>
        /// <param name="authenticationService">Service responsible for credential checks and authorized password changes.</param>
        /// <param name="userAuthenticationAuditService">Service that records administrative authentication activity.</param>
        public AuthController(
            FscAuthenticationService authenticationService,
            IUserAuthenticationAuditService userAuthenticationAuditService)
        {
            _authenticationService = authenticationService;
            _userAuthenticationAuditService = userAuthenticationAuditService;
        }

        /// <summary>Validates the supplied credentials and issues a cookie or returns the required second-factor challenge.</summary>
        /// <param name="request">Login credentials and session persistence preference from the request body.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Authenticated account information, a required challenge, or the matching failure response.</returns>
        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<IActionResult> Login(
            [FromBody] LoginRequest request,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Login))
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "Login is required."));

            if (string.IsNullOrWhiteSpace(request.Password))
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "Password is required."));

            var result = await _authenticationService.LoginAsync(
                new scp.filestorage.Services.Auth.LoginRequest
                {
                    Login = request.Login,
                    Password = request.Password,
                    TwoFactorCode = request.TwoFactorCode,
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    UserAgent = Request.Headers.UserAgent.FirstOrDefault()
                },
                cancellationToken);

            await _userAuthenticationAuditService.LogPasswordLoginAsync(
                HttpContext,
                request.Login,
                result,
                cancellationToken);

            if (result.RequiresTwoFactor)
            {
                return Ok(new LoginChallengeResponse
                {
                    RequiresTwoFactor = true,
                    TwoFactorMethod = result.TwoFactorMethod.ToString(),
                    ChallengeToken = result.ChallengeToken,
                    ChallengeExpiresUtc = result.ChallengeExpiresUtc
                });
            }

            if (!result.Succeeded || result.UserId is null)
                return CreateLoginFailure(result.Status);

            var principal = CreatePrincipal(result.UserId.Value, result.UserName, result.Roles, result.SecurityStamp);
            await SignInAsync(principal, request.Remember);

            return Ok(ToMeResponse(principal));
        }

        /// <summary>Validates the answer to a pending two-factor sign-in challenge.</summary>
        /// <param name="request">Pending challenge identifier and second-factor code from the request body.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Authenticated account information after verification, or a challenge failure response.</returns>
        [HttpPost("two-factor")]
        [AllowAnonymous]
        public async Task<IActionResult> VerifyTwoFactor(
            [FromBody] VerifyTwoFactorLoginRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _authenticationService.VerifyTwoFactorAsync(
                new VerifyTwoFactorRequest
                {
                    ChallengeToken = request.ChallengeToken,
                    Code = request.Code,
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    UserAgent = Request.Headers.UserAgent.FirstOrDefault()
                },
                cancellationToken);

            await _userAuthenticationAuditService.LogTwoFactorAsync(
                HttpContext,
                result,
                "TwoFactor",
                cancellationToken);

            return await CompleteTwoFactorSignInAsync(result, request.Remember);
        }

        /// <summary>Consumes a recovery code to complete the pending sign-in challenge.</summary>
        /// <param name="request">Pending challenge identifier and recovery code from the request body.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Authenticated account information after recovery, or a challenge failure response.</returns>
        [HttpPost("recovery-code")]
        [AllowAnonymous]
        public async Task<IActionResult> VerifyRecoveryCode(
            [FromBody] VerifyTwoFactorLoginRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _authenticationService.VerifyRecoveryCodeAsync(
                new VerifyTwoFactorRequest
                {
                    ChallengeToken = request.ChallengeToken,
                    Code = request.Code,
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    UserAgent = Request.Headers.UserAgent.FirstOrDefault()
                },
                cancellationToken);

            await _userAuthenticationAuditService.LogTwoFactorAsync(
                HttpContext,
                result,
                "RecoveryCode",
                cancellationToken);

            return await CompleteTwoFactorSignInAsync(result, request.Remember);
        }

        /// <summary>Issues the cookie after successful verification or maps the failure to a service response.</summary>
        /// <param name="result">Verified challenge outcome used to decide whether to issue a cookie.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        /// <returns>Account information after the cookie is issued, or the appropriate authentication failure.</returns>
        private async Task<IActionResult> CompleteTwoFactorSignInAsync(
            VerifyTwoFactorResult result,
            bool remember)
        {
            if (!result.Succeeded || result.UserId is null)
                return CreateTwoFactorFailure(result.Status);

            var principal = CreatePrincipal(result.UserId.Value, result.UserName, result.Roles, result.SecurityStamp);
            await SignInAsync(principal, remember);

            return Ok(ToMeResponse(principal));
        }

        /// <summary>Clears the browser authentication cookie.</summary>
        /// <returns>An empty successful response after signing out.</returns>
        [HttpPost("logout")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(ApiTokenAuthenticationExtensions.CookieScheme);
            return NoContent();
        }

        /// <summary>Returns the claims exposed for the current authenticated account.</summary>
        /// <returns>The account details available in the current browser session.</returns>
        [HttpGet("me")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
        public IActionResult Me()
        {
            return Ok(ToMeResponse(User));
        }

        /// <summary>Validates current and replacement passwords for the signed-in account before applying the change.</summary>
        /// <param name="request">Current and replacement passwords supplied by the signed-in account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or the request or authentication error.</returns>
        [HttpPost("change-password")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
        public async Task<IActionResult> ChangePassword(
            [FromBody] ChangePasswordRequest request,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.OldPassword))
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "Old password is required."));

            if (string.IsNullOrWhiteSpace(request.NewPassword))
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "New password is required."));

            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidUser", "Authenticated user is invalid."));

            var changed = await _authenticationService.ChangePasswordAsync(
                userId,
                request.OldPassword,
                request.NewPassword,
                cancellationToken);

            if (!changed)
                return Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidCredentials", "Old password is invalid."));

            return NoContent();
        }

        /// <summary>Projects the authenticated principal into the browser session response.</summary>
        /// <param name="principal">Web principal containing the authenticated account claims.</param>
        /// <returns>User, tenant and permission details derived from the principal.</returns>
        private static MeResponse ToMeResponse(ClaimsPrincipal principal)
        {
            return new MeResponse
            {
                Identifier = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? Guid.Empty.ToString(),
                Name = principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
                IsAdmin = principal.IsInRole("Admin"),
                TenantId = Guid.TryParse(principal.FindFirstValue("tenant_id"), out var tenantId)
                    ? tenantId
                    : null,
                Scopes = principal.FindAll("scope").Select(claim => claim.Value).ToArray()
            };
        }

        /// <summary>Issues a web authentication cookie for the supplied principal.</summary>
        /// <param name="principal">Web principal containing the authenticated account claims.</param>
        /// <param name="remember">Whether the web session should persist beyond the current browser session.</param>
        private async Task SignInAsync(ClaimsPrincipal principal, bool remember)
        {
            await HttpContext.SignInAsync(
                ApiTokenAuthenticationExtensions.CookieScheme,
                principal,
                new AuthenticationProperties
                {
                    IsPersistent = remember,
                    IssuedUtc = DateTimeOffset.UtcNow
                });
        }

        /// <summary>Builds a cookie principal with account, role and security-stamp claims.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="userName">Account display name to include in the authenticated identity.</param>
        /// <param name="roles">Roles included as claims in the web principal.</param>
        /// <param name="securityStamp">Account change marker used to validate the lifetime of issued sessions.</param>
        /// <returns>Principal used to issue a web authentication ticket.</returns>
        internal static ClaimsPrincipal CreatePrincipal(
            Guid userId,
            string userName,
            IReadOnlyList<string> roles,
            string securityStamp = "")
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.ToString()),
                new(ClaimTypes.Name, userName),
                new("security_stamp", securityStamp),
                new("auth_type", AuthType.WebApp)
            };

            foreach (var role in roles)
            {
                claims.Add(new Claim(ClaimTypes.Role, role));

                if (string.Equals(role, SystemRoles.Administrator, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    claims.Add(new Claim(ClaimTypes.Role, "Admin"));
                    claims.Add(new Claim("scope", "admin"));
                }
            }

            return new ClaimsPrincipal(new ClaimsIdentity(claims, ApiTokenAuthenticationExtensions.CookieScheme));
        }

        /// <summary>Maps password authentication failure states to HTTP status and error codes.</summary>
        /// <param name="status">Authentication state used to choose the HTTP error response.</param>
        /// <returns>The HTTP response appropriate to the password sign-in failure.</returns>
        private IActionResult CreateLoginFailure(AuthLoginStatus status)
        {
            return status switch
            {
                AuthLoginStatus.InvalidCredentials or AuthLoginStatus.UserNotFound or AuthLoginStatus.UserInactive or AuthLoginStatus.UserLocked =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidCredentials", "Login or password is invalid.")),
                AuthLoginStatus.PasswordExpired =>
                    StatusCode(StatusCodes.Status403Forbidden, ApiErrorResponse.Create(HttpContext, "PasswordExpired", "Password is expired.")),
                AuthLoginStatus.PasswordChangeRequired =>
                    StatusCode(StatusCodes.Status403Forbidden, ApiErrorResponse.Create(HttpContext, "PasswordChangeRequired", "Password change is required.")),
                _ =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidCredentials", "Login or password is invalid."))
            };
        }

        /// <summary>Maps second-factor failures to the corresponding HTTP error response.</summary>
        /// <param name="status">Authentication state used to choose the HTTP error response.</param>
        /// <returns>The HTTP response appropriate to the verification failure.</returns>
        private IActionResult CreateTwoFactorFailure(TwoFactorVerifyStatus status)
        {
            return status switch
            {
                TwoFactorVerifyStatus.InvalidChallenge =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidChallenge", "Two-factor challenge is invalid.")),
                TwoFactorVerifyStatus.ChallengeExpired =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "ChallengeExpired", "Two-factor challenge has expired.")),
                TwoFactorVerifyStatus.ChallengeBlocked =>
                    ForbidWithError("ChallengeBlocked", "Two-factor challenge is blocked."),
                TwoFactorVerifyStatus.InvalidCode =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidCode", "Two-factor code is invalid.")),
                TwoFactorVerifyStatus.MethodUnavailable =>
                    ForbidWithError("MethodUnavailable", "Two-factor method is unavailable."),
                TwoFactorVerifyStatus.UserInactive =>
                    ForbidWithError("UserInactive", "User account is inactive."),
                TwoFactorVerifyStatus.UserLocked =>
                    ForbidWithError("UserLocked", "User account is locked."),
                _ =>
                    Unauthorized(ApiErrorResponse.Create(HttpContext, "InvalidCode", "Two-factor code is invalid."))
            };
        }

        /// <summary>Builds an HTTP forbidden response with a structured error payload.</summary>
        /// <param name="code">Machine-readable reason for refusing the sign-in attempt.</param>
        /// <param name="message">Human-readable explanation included in the response body.</param>
        /// <returns>A forbidden response with a structured error body.</returns>
        private ObjectResult ForbidWithError(string code, string message)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiErrorResponse.Create(HttpContext, code, message));
        }
    }

    /// <summary>Carries the answer to a pending second-factor challenge and the cookie persistence preference.</summary>
    public sealed class VerifyTwoFactorLoginRequest
    {
        /// <summary>Gets or sets the challenge identifier returned by the initial sign-in step.</summary>
        public string ChallengeToken { get; set; } = string.Empty;
        /// <summary>Gets or sets the verification or recovery code supplied for the challenge.</summary>
        public string Code { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the client requested a persistent session cookie.</summary>
        public bool Remember { get; set; }
    }

    /// <summary>Describes the additional verification required to complete password sign-in.</summary>
    public sealed class LoginChallengeResponse
    {
        /// <summary>Gets or sets whether the user must complete a verification challenge to sign in.</summary>
        public bool RequiresTwoFactor { get; set; }
        /// <summary>Gets or sets the delivery or verification channel selected for the pending challenge.</summary>
        public string TwoFactorMethod { get; set; } = string.Empty;
        /// <summary>Gets or sets the challenge identifier returned by the initial sign-in step.</summary>
        public string? ChallengeToken { get; set; }
        /// <summary>Gets or sets the UTC time when the second-factor challenge expires.</summary>
        public DateTime? ChallengeExpiresUtc { get; set; }
    }

    /// <summary>Exposes the signed-in browser user's account identifier, tenant and permissions.</summary>
    public sealed class MeResponse
    {
        /// <summary>Gets or sets the authenticated user's account identifier.</summary>
        public string Identifier { get; set; } = string.Empty;
        /// <summary>Gets or sets the signed-in account name, or an empty string when the name claim is absent.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the authenticated principal has the administrator role.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the tenant identifier from the authenticated principal when the tenant claim is valid.</summary>
        public Guid? TenantId { get; set; }
        /// <summary>Gets or sets the scope claim values for the authenticated principal.</summary>
        public string[] Scopes { get; set; } = [];
    }

    /// <summary>Supplies the current and requested new password for the signed-in account.</summary>
    public sealed class ChangePasswordRequest
    {
        /// <summary>Gets or sets the current password used to authorize a password change.</summary>
        public string OldPassword { get; set; } = string.Empty;
        /// <summary>Gets or sets the replacement password to set for the account.</summary>
        public string NewPassword { get; set; } = string.Empty;
    }
}

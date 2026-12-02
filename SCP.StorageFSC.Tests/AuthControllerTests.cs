// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using scp.filestorage.Data.Models;
using scp.filestorage.Security;
using scp.filestorage.Services.Auth;
using SCP.StorageFSC.Controllers;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using System.Net;
using System.Security.Claims;
using AuthLoginRequest = scp.filestorage.Services.Auth.LoginRequest;

namespace SCP.StorageFSC.Tests
{
    /// <summary>
    /// Checks authentication responses, principal claims, password changes, and audit signals at the controller boundary.
    /// </summary>
    public sealed class AuthControllerTests
    {
        /// <summary>
        /// Verifies that failed sign-ins use a common unauthorized response across the supplied account states.
        /// </summary>
        /// <param name="status">Authentication service outcome used to test the public error.</param>
        [Theory]
        [InlineData(AuthLoginStatus.UserNotFound)]
        [InlineData(AuthLoginStatus.UserInactive)]
        [InlineData(AuthLoginStatus.UserLocked)]
        public async Task Login_DoesNotDiscloseUserExistenceOrState(AuthLoginStatus status)
        {
            var controller = CreateController(new FakeAuthenticationService { LoginResult = new LoginResult { Status = status } }, new ClaimsPrincipal(new ClaimsIdentity()));
            var response = await controller.Login(new AuthLoginRequest { Login = "user", Password = "wrong" }, TestContext.Current.CancellationToken);
            Assert.Equal("InvalidCredentials", Assert.IsType<ApiErrorResponse>(Assert.IsType<UnauthorizedObjectResult>(response).Value).ErrorCode);
        }

        /// <summary>
        /// Verifies that an administrator principal exposes the user identity, web authentication type, administrative roles, and admin scope.
        /// </summary>
        [Fact]
        public void CreatePrincipal_AdministratorRole_AddsWebUserAndAdminClaims()
        {
            var userId = Guid.CreateVersion7();

            var principal = AuthController.CreatePrincipal(
                userId,
                "Administrator",
                [SystemRoles.Administrator]);

            Assert.Equal(userId.ToString(), principal.FindFirstValue(ClaimTypes.NameIdentifier));
            Assert.Equal("Administrator", principal.FindFirstValue(ClaimTypes.Name));
            Assert.Equal(AuthType.WebApp, principal.FindFirstValue("auth_type"));
            Assert.True(principal.IsInRole(SystemRoles.Administrator));
            Assert.True(principal.IsInRole("Admin"));
            Assert.Contains(principal.FindAll("scope"), claim => claim.Value == "admin");
        }

        /// <summary>
        /// Verifies that a valid password change forwards both passwords and the principal's user ID before returning HTTP 204.
        /// </summary>
        [Fact]
        public async Task ChangePassword_WhenRequestIsValid_ChangesPasswordForAuthenticatedUser()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var userId = Guid.CreateVersion7();
            var authenticationService = new FakeAuthenticationService { ChangePasswordResult = true };
            var controller = CreateController(authenticationService, AuthController.CreatePrincipal(userId, "User", []));

            var result = await controller.ChangePassword(
                new ChangePasswordRequest
                {
                    OldPassword = "old-password",
                    NewPassword = "new-password"
                },
                cancellationToken);

            Assert.IsType<NoContentResult>(result);
            Assert.Equal(userId, authenticationService.ChangePasswordUserId);
            Assert.Equal("old-password", authenticationService.ChangePasswordCurrentPassword);
            Assert.Equal("new-password", authenticationService.ChangePasswordNewPassword);
        }

        /// <summary>
        /// Verifies that the authentication service's password rejection becomes an unauthorized response with the invalid-credentials code.
        /// </summary>
        [Fact]
        public async Task ChangePassword_WhenOldPasswordIsInvalid_ReturnsUnauthorized()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var userId = Guid.CreateVersion7();
            var authenticationService = new FakeAuthenticationService { ChangePasswordResult = false };
            var controller = CreateController(authenticationService, AuthController.CreatePrincipal(userId, "User", []));

            var result = await controller.ChangePassword(
                new ChangePasswordRequest
                {
                    OldPassword = "wrong-password",
                    NewPassword = "new-password"
                },
                cancellationToken);

            var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result);
            var error = Assert.IsType<ApiErrorResponse>(unauthorized.Value);
            Assert.Equal("InvalidCredentials", error.ErrorCode);
        }

        /// <summary>
        /// Verifies that missing identity returns an invalid-user response and leaves the password service uncalled.
        /// </summary>
        [Fact]
        public async Task ChangePassword_WhenUserIdClaimIsMissing_ReturnsUnauthorizedWithoutChangingPassword()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var authenticationService = new FakeAuthenticationService();
            var controller = CreateController(
                authenticationService,
                new ClaimsPrincipal(new ClaimsIdentity(authenticationType: "Test")));

            var result = await controller.ChangePassword(
                new ChangePasswordRequest
                {
                    OldPassword = "old-password",
                    NewPassword = "new-password"
                },
                cancellationToken);

            var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result);
            var error = Assert.IsType<ApiErrorResponse>(unauthorized.Value);
            Assert.Equal("InvalidUser", error.ErrorCode);
            Assert.Null(authenticationService.ChangePasswordUserId);
        }

        /// <summary>
        /// Verifies that a rejected login passes the submitted login and invalid-credentials result to the audit service.
        /// </summary>
        [Fact]
        public async Task Login_WhenInvalidCredentials_LogsAuditFailureWithClientContext()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var authenticationService = new FakeAuthenticationService
            {
                LoginResult = new LoginResult
                {
                    Status = AuthLoginStatus.InvalidCredentials
                }
            };
            var auditService = new FakeUserAuthenticationAuditService();
            var controller = CreateController(
                authenticationService,
                new ClaimsPrincipal(new ClaimsIdentity()),
                auditService);

            controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5");
            controller.HttpContext.Request.Path = "/auth/login";

            var result = await controller.Login(
                new AuthLoginRequest
                {
                    Login = "user@example.com",
                    Password = "wrong-password"
                },
                cancellationToken);

            Assert.IsType<UnauthorizedObjectResult>(result);
            Assert.Equal("user@example.com", auditService.PasswordLoginLogin);
            Assert.NotNull(auditService.PasswordLoginResult);
            Assert.Equal(AuthLoginStatus.InvalidCredentials, auditService.PasswordLoginResult.Status);
        }

        /// <summary>
        /// Verifies that an invalid code returns unauthorized and records a two-factor audit failure.
        /// </summary>
        [Fact]
        public async Task VerifyTwoFactor_WhenCodeIsInvalid_LogsTwoFactorAuditFailure()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var authenticationService = new FakeAuthenticationService
            {
                VerifyTwoFactorResult = new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidCode
                }
            };
            var auditService = new FakeUserAuthenticationAuditService();
            var controller = CreateController(
                authenticationService,
                new ClaimsPrincipal(new ClaimsIdentity()),
                auditService);

            var result = await controller.VerifyTwoFactor(
                new VerifyTwoFactorLoginRequest
                {
                    ChallengeToken = "challenge",
                    Code = "000000"
                },
                cancellationToken);

            Assert.IsType<UnauthorizedObjectResult>(result);
            Assert.Equal("TwoFactor", auditService.TwoFactorEventType);
            Assert.NotNull(auditService.TwoFactorResult);
            Assert.Equal(TwoFactorVerifyStatus.InvalidCode, auditService.TwoFactorResult.Status);
        }

        /// <summary>
        /// Builds a controller with the test principal and HTTP context used by authentication actions.
        /// </summary>
        /// <param name="authenticationService">Authentication service controlled by the test.</param>
        /// <param name="user">Principal installed on the request context.</param>
        /// <param name="auditService">Optional audit spy, defaulting to an empty capture service.</param>
        /// <returns>Controller configured for direct action calls.</returns>
        private static AuthController CreateController(
            IAuthenticationService authenticationService,
            ClaimsPrincipal user,
            IUserAuthenticationAuditService? auditService = null)
        {
            return new AuthController(
                authenticationService,
                auditService ?? new FakeUserAuthenticationAuditService())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = user
                    }
                }
            };
        }

        /// <summary>
        /// Supplies controllable controller authentication results and captures password-change calls.
        /// </summary>
        private sealed class FakeAuthenticationService : IAuthenticationService
        {
            /// <summary>
            /// Gets or sets the sign-in result returned by the fake authentication service.
            /// </summary>
            public LoginResult LoginResult { get; init; } = new();
            /// <summary>
            /// Gets or sets the outcome returned for verification of the fixture challenge.
            /// </summary>
            public VerifyTwoFactorResult VerifyTwoFactorResult { get; init; } = new();
            /// <summary>
            /// Gets or sets whether the fake accepts a password change.
            /// </summary>
            public bool ChangePasswordResult { get; init; }
            /// <summary>
            /// Gets the user ID received by the latest password change call.
            /// </summary>
            public Guid? ChangePasswordUserId { get; private set; }
            /// <summary>
            /// Gets the current password submitted to the fake.
            /// </summary>
            public string? ChangePasswordCurrentPassword { get; private set; }
            /// <summary>
            /// Gets the replacement password submitted to the fake.
            /// </summary>
            public string? ChangePasswordNewPassword { get; private set; }

            /// <summary>
            /// Supplies the login result configured by the test.
            /// </summary>
            /// <param name="request">Login input passed by the controller and unused by the fixture.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            /// <returns>Configured outcome for the sign-in attempt.</returns>
            public Task<LoginResult> LoginAsync(AuthLoginRequest request, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(LoginResult);
            }

            /// <summary>
            /// Supplies the two-factor result configured by the test.
            /// </summary>
            /// <param name="request">Challenge response passed by the controller and unused by the fixture.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            /// <returns>Configured challenge verification outcome.</returns>
            public Task<VerifyTwoFactorResult> VerifyTwoFactorAsync(VerifyTwoFactorRequest request, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(VerifyTwoFactorResult);
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="request">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<VerifyTwoFactorResult> VerifyRecoveryCodeAsync(VerifyTwoFactorRequest request, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="issuer">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<AuthenticatorSetupResult> BeginEnableAuthenticatorAsync(Guid userId, string issuer, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="code">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<TwoFactorSetupStatus> ConfirmEnableAuthenticatorAsync(Guid userId, string code, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<bool> DisableTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="lockedUntilUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<bool> LockUserAsync(Guid userId, DateTime lockedUntilUtc, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<bool> UnlockUserAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            /// <summary>
            /// Captures the requested password change and reports the outcome selected by the test.
            /// </summary>
            /// <param name="userId">Account receiving the change.</param>
            /// <param name="currentPassword">Existing password supplied by the caller.</param>
            /// <param name="newPassword">Replacement password supplied by the caller.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            /// <returns>Configured indicator of whether to accept the change.</returns>
            public Task<bool> ChangePasswordAsync(
                Guid userId,
                string currentPassword,
                string newPassword,
                CancellationToken cancellationToken = default)
            {
                ChangePasswordUserId = userId;
                ChangePasswordCurrentPassword = currentPassword;
                ChangePasswordNewPassword = newPassword;

                return Task.FromResult(ChangePasswordResult);
            }

            /// <summary>
            /// Rejects an operation this fixture intentionally leaves unsupported.
            /// </summary>
            /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
            /// <returns>No value is returned because the operation throws.</returns>
            /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
            public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }
        }

        /// <summary>
        /// Captures password and second-factor audit inputs for assertions on controller failures.
        /// </summary>
        private sealed class FakeUserAuthenticationAuditService : IUserAuthenticationAuditService
        {
            /// <summary>
            /// Gets the login captured in the most recent password audit call.
            /// </summary>
            public string? PasswordLoginLogin { get; private set; }
            /// <summary>
            /// Gets the captured result of the password login.
            /// </summary>
            public LoginResult? PasswordLoginResult { get; private set; }
            /// <summary>
            /// Gets the event type captured when a two-factor challenge is audited.
            /// </summary>
            public string? TwoFactorEventType { get; private set; }
            /// <summary>
            /// Gets the challenge result captured by the audit spy.
            /// </summary>
            public VerifyTwoFactorResult? TwoFactorResult { get; private set; }

            /// <summary>
            /// Captures the login and password authentication result for controller assertions.
            /// </summary>
            /// <param name="context">HTTP context supplied for the audit call.</param>
            /// <param name="login">Submitted login recorded by the authentication flow.</param>
            /// <param name="result">Authentication outcome passed to the audit service.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            public Task LogPasswordLoginAsync(
                HttpContext context,
                string login,
                LoginResult result,
                CancellationToken cancellationToken = default)
            {
                PasswordLoginLogin = login;
                PasswordLoginResult = result;
                return Task.CompletedTask;
            }

            /// <summary>
            /// Captures the result and event type of a two-factor audit call.
            /// </summary>
            /// <param name="context">HTTP context supplied for the audit call.</param>
            /// <param name="result">Authentication outcome passed to the audit service.</param>
            /// <param name="eventType">Name of the factor verification event.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            public Task LogTwoFactorAsync(
                HttpContext context,
                VerifyTwoFactorResult result,
                string eventType,
                CancellationToken cancellationToken = default)
            {
                TwoFactorResult = result;
                TwoFactorEventType = eventType;
                return Task.CompletedTask;
            }

            /// <summary>
            /// Builds an empty audit page using the requested pagination values.
            /// </summary>
            /// <param name="userId">Optional user filter supplied by the caller. The fake contains no notifications.</param>
            /// <param name="pageNumber">Page number copied into the response.</param>
            /// <param name="pageSize">Page size copied into the response.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            /// <returns>Empty notification page with the requested page number and size.</returns>
            public Task<UserAuthenticationNotificationPageDto> GetNotificationsAsync(
                Guid? userId = null,
                int pageNumber = 1,
                int pageSize = 20,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new UserAuthenticationNotificationPageDto
                {
                    PageNumber = pageNumber,
                    PageSize = pageSize,
                    TotalCount = 0,
                    Items = []
                });
            }
        }
    }
}

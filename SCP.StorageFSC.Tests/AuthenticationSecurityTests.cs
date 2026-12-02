// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services.Auth;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Schema;
using System.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SCP.StorageFSC.Controllers;
using SCP.StorageFSC.Security;
using System.Security.Claims;
using AuthenticationService = scp.filestorage.Services.Auth.AuthenticationService;
using OtpNet;
using scp.filestorage.Services.TwoFactor;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Routing;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;
using SCP.StorageFSC.Data.Repositories;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises account revocation, tenant authorization, and two-factor challenges with persisted authentication state.
/// </summary>
public sealed class AuthenticationSecurityTests
{
    /// <summary>
    /// Verifies that changing two-factor state updates security fields and rotates the security stamp while preserving the persisted profile and password hash.
    /// </summary>
    /// <param name="enable">Whether the operation enables or disables two-factor authentication.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoFactorMutation_UpdatesUserAndMethodsWithoutChangingProfile(bool enable)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var methods = new UserTwoFactorMethodRepository(fixture);
        var method = (await methods.GetByUserAndTypeAsync(fixture.User.Id, TwoFactorMethodType.AuthenticatorApp, TestContext.Current.CancellationToken))!;
        method.IsEnabled = !enable;
        method.IsConfirmed = !enable;
        await methods.UpdateAsync(method, TestContext.Current.CancellationToken);
        fixture.User.TwoFactorEnabled = !enable;
        await fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken);
        var originalStamp = fixture.User.SecurityStamp;
        fixture.AfterUserRead = () =>
        {
            fixture.User.Name = "New profile name";
            fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        if (enable)
            Assert.Equal(TwoFactorSetupStatus.Success, await fixture.Service.ConfirmEnableAuthenticatorAsync(fixture.User.Id, fixture.AuthenticatorCode, TestContext.Current.CancellationToken));
        else
            Assert.True(await fixture.Service.DisableTwoFactorAsync(fixture.User.Id, TestContext.Current.CancellationToken));
        var stored = (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!;
        var storedMethod = (await methods.GetByIdAsync(method.Id, TestContext.Current.CancellationToken))!;
        Assert.Equal(enable, stored.TwoFactorEnabled);
        Assert.Equal(enable, storedMethod.IsEnabled);
        Assert.Equal(enable, storedMethod.IsDefault);
        if (enable) Assert.True(storedMethod.IsConfirmed);
        Assert.Equal("New profile name", stored.Name);
        Assert.Equal(fixture.User.PasswordHash, stored.PasswordHash);
        Assert.NotEqual(originalStamp, stored.SecurityStamp);
    }

    /// <summary>
    /// Verifies that completing a challenge rejects an expiry change already committed to storage.
    /// </summary>
    [Fact]
    public async Task ChallengeCompletion_RechecksPersistedExpiryBeforeConsumption()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        fixture.BeforeHash = value =>
        {
            // Wait until the recovery code is checked so completion sees an expiration committed after the first challenge read.
            if (value != "recovery") return;
            var expired = fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken).GetAwaiter().GetResult()!;
            expired.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            fixture.Challenges.UpdateAsync(expired, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        var result = await fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "recovery"), TestContext.Current.CancellationToken);
        Assert.Equal(TwoFactorVerifyStatus.InvalidChallenge, result.Status);
    }

    /// <summary>
    /// Verifies that a concurrent account revocation takes precedence over a pending security change and preserves both account and factor state.
    /// </summary>
    /// <param name="operation">Security operation to attempt while the stored account is revoked.</param>
    [Theory]
    [InlineData("password")]
    [InlineData("confirm")]
    [InlineData("disable")]
    [InlineData("lock")]
    [InlineData("unlock")]
    public async Task SecurityMutation_CannotOverwriteConcurrentRevocation(string operation)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var methods = new UserTwoFactorMethodRepository(fixture);
        var method = (await methods.GetByUserAndTypeAsync(fixture.User.Id, TwoFactorMethodType.AuthenticatorApp, TestContext.Current.CancellationToken))!;
        if (operation == "confirm")
        {
            method.IsEnabled = false;
            method.IsConfirmed = false;
            await methods.UpdateAsync(method, TestContext.Current.CancellationToken);
        }
        fixture.AfterUserRead = () =>
        {
            fixture.User.IsActive = false;
            fixture.User.SecurityStamp = "revoked";
            fixture.User.PasswordHash = "reset-password-hash";
            fixture.User.Name = "New profile name";
            fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        var service = fixture.Service;
        var accepted = operation switch
        {
            "password" => await service.ChangePasswordAsync(fixture.User.Id, "password", "new-password", TestContext.Current.CancellationToken),
            "confirm" => await service.ConfirmEnableAuthenticatorAsync(fixture.User.Id, fixture.AuthenticatorCode, TestContext.Current.CancellationToken) == TwoFactorSetupStatus.Success,
            "disable" => await service.DisableTwoFactorAsync(fixture.User.Id, TestContext.Current.CancellationToken),
            "lock" => await service.LockUserAsync(fixture.User.Id, DateTime.UtcNow.AddMinutes(15), TestContext.Current.CancellationToken),
            _ => await service.UnlockUserAsync(fixture.User.Id, TestContext.Current.CancellationToken)
        };
        Assert.False(accepted);
        var stored = (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!;
        Assert.False(stored.IsActive);
        Assert.Equal("revoked", stored.SecurityStamp);
        Assert.Equal("reset-password-hash", stored.PasswordHash);
        Assert.Equal("New profile name", stored.Name);
        var storedMethod = (await methods.GetByIdAsync(method.Id, TestContext.Current.CancellationToken))!;
        Assert.Equal(method.IsEnabled, storedMethod.IsEnabled);
        Assert.Equal(method.IsConfirmed, storedMethod.IsConfirmed);
    }

    /// <summary>
    /// Verifies that replacing a password hash leaves a concurrently updated display name intact.
    /// </summary>
    [Fact]
    public async Task PasswordChange_PreservesConcurrentProfileUpdate()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        fixture.BeforePasswordVerification = () =>
        {
            fixture.User.Name = "New profile name";
            fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        Assert.True(await fixture.Service.ChangePasswordAsync(fixture.User.Id, "password", "new-password", TestContext.Current.CancellationToken));
        var stored = (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!;
        Assert.Equal("New profile name", stored.Name);
        Assert.True(new PasswordHashService().VerifyPassword(stored, "new-password"));
    }

    /// <summary>
    /// Verifies that an active token owner resolves the token's read scope without gaining write or admin access.
    /// </summary>
    [Fact]
    public async Task ApiTokenValidation_AcceptsActiveOwnerAndPreservesPermissions()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var tokens = new ApiTokenRepository(fixture);
        await tokens.InsertAsync(new ApiToken { UserId = fixture.User.Id, TokenHash = TokenHashHelper.ComputeSha256("token"), IsActive = true, CanRead = true }, TestContext.Current.CancellationToken);
        var result = await new ApiTokenService(tokens, fixture.Users).ValidateAsync("token", TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Contains("files.read", result.Scopes);
        Assert.DoesNotContain("files.write", result.Scopes);
        Assert.DoesNotContain("admin", result.Scopes);
    }

    /// <summary>
    /// Verifies that an authorized web request reaches the target action with no authorization result overriding it.
    /// </summary>
    /// <param name="admin">Whether to grant the web account administrative privileges.</param>
    /// <param name="mode">Tenant selection mode required by the action.</param>
    /// <param name="permission">Tenant permission required by the action.</param>
    [Theory]
    [InlineData(true, TenantAccessMode.AdminOnly, TenantPermission.Admin)]
    [InlineData(false, TenantAccessMode.Authenticated, TenantPermission.Read)]
    public async Task TenantAccess_AllowsAuthorizedWebUsers(bool admin, TenantAccessMode mode, TenantPermission permission)
    {
        var http = new DefaultHttpContext { User = AuthController.CreatePrincipal(Guid.NewGuid(), "user", admin ? ["Admin"] : []) };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
        var executed = false;
        await new TenantAccessFilter(new DenyAuthorization(), new TenantAccessOptions { AccessMode = mode, RequiredPermission = permission }).OnActionExecutionAsync(context, () => { executed = true; return Task.FromResult(new ActionExecutedContext(context, [], new object())); });
        Assert.True(executed);
        Assert.Null(context.Result);
    }

    /// <summary>
    /// Verifies that an API token fails validation when its stored owner is unavailable.
    /// </summary>
    /// <param name="state">Owner state to arrange before validation.</param>
    [Theory]
    [InlineData("inactive")]
    [InlineData("locked")]
    [InlineData("deleted")]
    public async Task ApiTokenValidation_DeniesUnavailableOwner(string state)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var tokens = new ApiTokenRepository(fixture);
        await tokens.InsertAsync(new ApiToken { UserId = fixture.User.Id, TokenHash = TokenHashHelper.ComputeSha256("token"), IsActive = true, IsAdmin = true }, TestContext.Current.CancellationToken);
        if (state == "inactive") fixture.User.IsActive = false;
        if (state == "locked") fixture.User.IsLocked = true;
        await fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken);
        if (state == "deleted") await fixture.Users.DeleteAsync(fixture.User.Id, TestContext.Current.CancellationToken);
        Assert.Null(await new ApiTokenService(tokens, fixture.Users).ValidateAsync("token", TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the filter returns HTTP 403 without invoking the action when the web user lacks the required access.
    /// </summary>
    /// <param name="admin">Whether the test web principal has an admin role.</param>
    /// <param name="mode">Tenant selection mode required by the action.</param>
    /// <param name="permission">Tenant permission required by the action.</param>
    [Theory]
    [InlineData(false, TenantAccessMode.AdminOnly, TenantPermission.None)]
    [InlineData(false, TenantAccessMode.Authenticated, TenantPermission.Admin)]
    [InlineData(false, TenantAccessMode.AdminOrSameTenant, TenantPermission.None)]
    public async Task TenantAccess_DoesNotBypassWebUserRestrictions(bool admin, TenantAccessMode mode, TenantPermission permission)
    {
        var http = new DefaultHttpContext { User = AuthController.CreatePrincipal(Guid.NewGuid(), "user", admin ? ["Admin"] : []) };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
        var executed = false;
        await new TenantAccessFilter(new DenyAuthorization(), new TenantAccessOptions { AccessMode = mode, RequiredPermission = permission }).OnActionExecutionAsync(context, () => { executed = true; return Task.FromResult(new ActionExecutedContext(context, [], new object())); });
        Assert.False(executed);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    /// <summary>
    /// Supplies a tenant authorization service that rejects access checks.
    /// </summary>
    private sealed class DenyAuthorization : ITenantAuthorizationService
    {
        /// <summary>
        /// Rejects attempts to obtain an authorized tenant context.
        /// </summary>
        /// <returns>No tenant context is returned because access is denied.</returns>
        /// <exception cref="TenantAccessDeniedException">Whenever the caller asks for a tenant context.</exception>
        public CurrentTenantContext GetRequiredCurrentTenant() => throw new TenantAccessDeniedException("Denied");
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public void DemandAuthenticated() => throw new TenantAccessDeniedException("Denied");
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public void DemandAdmin() => throw new TenantAccessDeniedException("Denied");
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <param name="permission">Permission the caller requests.</param>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public void DemandPermission(TenantPermission permission) => throw new TenantAccessDeniedException("Denied");
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID supplied for the authorization check.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) => throw new TenantAccessDeniedException("Denied");
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <param name="tenantGuid">Public tenant ID supplied for the authorization check.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default) => throw new TenantAccessDeniedException("Denied");
    }

    /// <summary>
    /// Verifies that a sign-in racing with revocation cannot reactivate the account or overwrite its security stamp and replacement hash.
    /// </summary>
    /// <param name="password">Password supplied by the pending login.</param>
    [Theory]
    [InlineData("password")]
    [InlineData("wrong")]
    public async Task InFlightPasswordLogin_CannotRestoreRevokedAccountState(string password)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        fixture.BeforePasswordVerification = () =>
        {
            fixture.User.IsActive = false;
            fixture.User.SecurityStamp = "revoked";
            fixture.User.PasswordHash = "reset-password-hash";
            fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        var result = await fixture.Service.LoginAsync(new LoginRequest { Login = "user", Password = password }, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        var stored = (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!;
        Assert.False(stored.IsActive);
        Assert.Equal("revoked", stored.SecurityStamp);
        Assert.Equal("reset-password-hash", stored.PasswordHash);
    }

    /// <summary>
    /// Verifies that two failed password checks running concurrently both contribute to the stored login failure count.
    /// </summary>
    [Fact]
    public async Task ConcurrentIncorrectPasswords_AccumulateFailedAttempts()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        using var barrier = new Barrier(2);
        // Align the two password checks before either request can persist its failed-attempt count.
        fixture.BeforePasswordVerification = () => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => fixture.Service.LoginAsync(new LoginRequest { Login = "user", Password = "wrong" }, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));
        Assert.All(results, result => Assert.Equal(AuthLoginStatus.InvalidCredentials, result.Status));
        Assert.Equal(2, (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!.FailedLoginCount);
    }

    /// <summary>
    /// Verifies that the browser-origin filter returns HTTP 403 for the supplied cross-origin context.
    /// </summary>
    /// <param name="origin">Origin header supplied to the filter.</param>
    /// <param name="fetchSite">Fetch-site header supplied to the filter.</param>
    [Theory]
    [InlineData("https://other.example", "cross-site")]
    [InlineData("https://sibling.example.com", "same-site")]
    [InlineData("null", "cross-site")]
    [InlineData("", "same-site")]
    public void AuthController_RejectsBrowserCrossOriginMutation(string origin, string fetchSite)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("storage.example.com");
        http.Request.Method = "POST";
        if (origin.Length > 0) http.Request.Headers.Origin = origin;
        http.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        var filters = typeof(AuthController).GetCustomAttributes(true).OfType<ActionFilterAttribute>().ToArray();
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
        foreach (var filter in filters) filter.OnActionExecuting(context);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    /// <summary>
    /// Verifies that a challenge issued before the account's security stamp changes is rejected at verification.
    /// </summary>
    /// <param name="recovery">Whether to complete the challenge with a recovery code.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingChallenge_IsInvalidatedBySecurityStampChange(bool recovery)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        fixture.User.SecurityStamp = "revoked";
        await fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken);
        var request = Request(challenge, recovery ? "recovery" : fixture.AuthenticatorCode);
        var result = recovery
            ? await fixture.Service.VerifyRecoveryCodeAsync(request, TestContext.Current.CancellationToken)
            : await fixture.Service.VerifyTwoFactorAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(TwoFactorVerifyStatus.InvalidChallenge, result.Status);
    }

    /// <summary>
    /// Verifies that two challenges cannot both consume the same authenticator code.
    /// </summary>
    [Fact]
    public async Task AuthenticatorCode_CannotBeReusedAcrossChallenges()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var first = await fixture.CreateChallengeAsync();
        var second = await fixture.CreateChallengeAsync();
        var code = fixture.AuthenticatorCode;
        Assert.True((await fixture.Service.VerifyTwoFactorAsync(Request(first, code), TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(TwoFactorVerifyStatus.InvalidCode, (await fixture.Service.VerifyTwoFactorAsync(Request(second, code), TestContext.Current.CancellationToken)).Status);
    }

    /// <summary>
    /// Verifies that concurrent bad recovery codes each increment the persisted challenge failure count.
    /// </summary>
    [Fact]
    public async Task ConcurrentIncorrectRecoveryCodes_AccumulateFailedAttempts()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        using var barrier = new Barrier(2);
        // Synchronize the invalid code checks while leaving challenge-token hashing unblocked.
        fixture.BeforeHash = value => { if (value == "wrong") Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10))); };
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "wrong"), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));
        Assert.All(attempts, result => Assert.Equal(TwoFactorVerifyStatus.InvalidCode, result.Status));
        Assert.Equal(2, (await fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken))!.FailedAttemptCount);
    }

    /// <summary>
    /// Verifies that cookie validation clears the principal when the persisted account state revokes its session.
    /// </summary>
    /// <param name="reason">Account state change applied before validating the cookie.</param>
    [Theory]
    [InlineData("stamp")]
    [InlineData("inactive")]
    [InlineData("locked")]
    [InlineData("deleted")]
    [InlineData("role")]
    public async Task CookieValidation_RejectsRevokedSession(string reason)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var principal = AuthController.CreatePrincipal(fixture.User.Id, "user", reason == "role" ? ["Admin"] : [], fixture.User.SecurityStamp);
        if (reason == "stamp") fixture.User.SecurityStamp = "changed";
        if (reason == "inactive") fixture.User.IsActive = false;
        if (reason == "locked") fixture.User.IsLocked = true;
        await fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken);
        if (reason == "deleted") await fixture.Users.DeleteAsync(fixture.User.Id, TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(fixture.Users);
        services.AddSingleton<IUserRoleRepository>(new UserRoleRepository(fixture));
        services.AddApiTokenAuthentication();
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ApiTokenAuthenticationExtensions.CookieScheme);
        var context = new DefaultHttpContext { RequestServices = provider };
        var validation = new CookieValidatePrincipalContext(context, new AuthenticationScheme(ApiTokenAuthenticationExtensions.CookieScheme, null, typeof(CookieAuthenticationHandler)), options, new AuthenticationTicket(principal, ApiTokenAuthenticationExtensions.CookieScheme));
        await options.Events.OnValidatePrincipal(validation);
        Assert.Null(validation.Principal);
    }

    /// <summary>
    /// Verifies that a cookie principal with a current account state and security stamp is retained.
    /// </summary>
    [Fact]
    public async Task CookieValidation_AcceptsCurrentSession()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(fixture.Users);
        services.AddSingleton<IUserRoleRepository>(new UserRoleRepository(fixture));
        services.AddApiTokenAuthentication();
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ApiTokenAuthenticationExtensions.CookieScheme);
        var principal = AuthController.CreatePrincipal(fixture.User.Id, "user", [], fixture.User.SecurityStamp);
        var context = new DefaultHttpContext { RequestServices = provider };
        var validation = new CookieValidatePrincipalContext(context, new AuthenticationScheme(ApiTokenAuthenticationExtensions.CookieScheme, null, typeof(CookieAuthenticationHandler)), options, new AuthenticationTicket(principal, ApiTokenAuthenticationExtensions.CookieScheme));
        await options.Events.OnValidatePrincipal(validation);
        Assert.Same(principal, validation.Principal);
    }

    /// <summary>
    /// Verifies that a stale copy of a challenge cannot overwrite the persisted completion.
    /// </summary>
    [Fact]
    public async Task ChallengeRepository_StaleCompletionCannotSucceedTwice()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        var stale = (await fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken))!;
        challenge.Status = stale.Status = UserLoginChallengeStatus.Completed;
        challenge.CompletedUtc = stale.CompletedUtc = DateTime.UtcNow;
        Assert.True(await fixture.Challenges.UpdateAsync(challenge, TestContext.Current.CancellationToken));
        Assert.False(await fixture.Challenges.UpdateAsync(stale, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that challenge consumption survives a reload and prevents a second verification.
    /// </summary>
    [Fact]
    public async Task CompletedChallenge_CannotBeReplayedAfterReload()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        var first = await fixture.Service.VerifyTwoFactorAsync(Request(challenge, fixture.AuthenticatorCode), TestContext.Current.CancellationToken);
        var replay = await fixture.Service.VerifyTwoFactorAsync(Request(challenge, fixture.AuthenticatorCode), TestContext.Current.CancellationToken);
        Assert.True(first.Succeeded);
        Assert.Equal(TwoFactorVerifyStatus.InvalidChallenge, replay.Status);
    }

    /// <summary>
    /// Verifies that hitting the recovery attempt limit persists the blocked status across service reload.
    /// </summary>
    [Fact]
    public async Task FailedRecoveryAttempts_BlockChallengeAfterReload()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        for (var i = 0; i < 5; i++)
            Assert.Equal(TwoFactorVerifyStatus.InvalidCode, (await fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "wrong"), TestContext.Current.CancellationToken)).Status);
        var blocked = await fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "recovery"), TestContext.Current.CancellationToken);
        Assert.False(blocked.Succeeded);
        Assert.Equal(UserLoginChallengeStatus.Blocked, (await fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken))!.Status);
    }

    /// <summary>
    /// Verifies that an unavailable account fails recovery verification without consuming its unused code.
    /// </summary>
    /// <param name="active">Whether the persisted user is active.</param>
    /// <param name="locked">Whether the persisted user is locked.</param>
    /// <param name="expected">Verification status expected for the resulting account state.</param>
    [Theory]
    [InlineData(false, false, TwoFactorVerifyStatus.UserInactive)]
    [InlineData(true, true, TwoFactorVerifyStatus.UserLocked)]
    public async Task RecoveryCode_RejectsInactiveOrLockedUser(bool active, bool locked, TwoFactorVerifyStatus expected)
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        fixture.User.IsActive = active;
        fixture.User.IsLocked = locked;
        await fixture.Users.UpdateAsync(fixture.User, TestContext.Current.CancellationToken);
        var result = await fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "recovery"), TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Status);
        Assert.NotNull(await fixture.Recovery.GetUnusedByHashAsync(fixture.User.Id, fixture.Hash.HashSecret("recovery"), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that storing a blocked challenge retains its second-factor reference and failed-attempt counters.
    /// </summary>
    [Fact]
    public async Task ChallengeRepository_RoundTripsSecurityFields()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var factor = new UserTwoFactorChallenge { UserId = fixture.User.Id, CodeHash = "hash", Destination = "user@example.com", ExpiresUtc = DateTime.UtcNow.AddMinutes(5) };
        await new UserTwoFactorChallengeRepository(fixture).InsertAsync(factor, TestContext.Current.CancellationToken);
        var challenge = new UserLoginChallenge { UserId = fixture.User.Id, ChallengeTokenHash = "hash", ExpiresUtc = DateTime.UtcNow.AddMinutes(5), TwoFactorChallengeId = factor.Id, Status = UserLoginChallengeStatus.Blocked, FailedAttemptCount = 3, MaxFailedAttemptCount = 3 };
        await fixture.Challenges.InsertAsync(challenge, TestContext.Current.CancellationToken);
        var loaded = await fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(loaded);
        Assert.Equal(factor.Id, loaded.TwoFactorChallengeId);
        Assert.Equal(UserLoginChallengeStatus.Blocked, loaded.Status);
        Assert.Equal(3, loaded.FailedAttemptCount);
        Assert.Equal(3, loaded.MaxFailedAttemptCount);
    }

    /// <summary>
    /// Constructs a verification request tied to a persisted login challenge.
    /// </summary>
    /// <param name="challenge">Challenge whose token is copied into the request.</param>
    /// <param name="code">Authenticator or recovery code to verify.</param>
    /// <returns>Verification request for the recorded challenge.</returns>
    private static VerifyTwoFactorRequest Request(UserLoginChallenge challenge, string code) => new() { ChallengeToken = challenge.ChallengeTokenHash, Code = code };

    /// <summary>
    /// Owns the SQLite authentication fixture and its repositories and provides hooks for arranging concurrent security operations.
    /// </summary>
    internal sealed class AuthDatabase : IDbConnectionFactory, IDisposable
    {
        /// <summary>
        /// Fixed Base32 secret shared by the fixture authenticator and the code generator.
        /// </summary>
        private const string TotpSecret = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";
        /// <summary>
        /// Unique temporary SQLite database path owned by this fixture.
        /// </summary>
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"auth-security-{Guid.NewGuid():N}.db");
        /// <summary>
        /// Gets the user seeded into the fixture database.
        /// </summary>
        public User User { get; } = new() { Name = "user", NormalizedName = "USER", PasswordHash = "hash" };
        /// <summary>
        /// Gets a user repository connected to the fixture database.
        /// </summary>
        public UserRepository Users => new(this);
        /// <summary>
        /// Gets a login challenge repository connected to the fixture database.
        /// </summary>
        public UserLoginChallengeRepository Challenges => new(this);
        /// <summary>
        /// Gets a recovery-code repository connected to the fixture database.
        /// </summary>
        public UserRecoveryCodeRepository Recovery => new(this);
        /// <summary>
        /// Gets or sets a hook invoked before hashing the challenge secret.
        /// </summary>
        public Action<string>? BeforeHash { get; set; }
        /// <summary>
        /// Gets or sets a hook invoked before verifying a password.
        /// </summary>
        public Action? BeforePasswordVerification { get; set; }
        /// <summary>
        /// Gets or sets a hook invoked after the wrapped user repository loads an account.
        /// </summary>
        public Action? AfterUserRead { get; set; }
        /// <summary>
        /// Gets the deterministic secret hasher that invokes the fixture hook.
        /// </summary>
        public IAuthenticationHashService Hash => new PlainHash(this);
        /// <summary>
        /// Gets the current one-time password derived from the fixed authenticator secret.
        /// </summary>
        public string AuthenticatorCode => new Totp(Base32Encoding.ToBytes(TotpSecret)).ComputeTotp();
        /// <summary>
        /// Gets an authentication service backed by the fixture database and timing hooks.
        /// </summary>
        public AuthenticationService Service => new(new UserReadTiming(this), new UserTwoFactorMethodRepository(this), new UserTwoFactorChallengeRepository(this), Challenges, Recovery, new UserRoleRepository(this), new Passwords(this), Hash, new PlainProtector(), new TotpService(Options.Create(new TotpOptions())), new NoDelivery(), new NoQr());
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={_path};Pooling=False");
        /// <summary>
        /// Registers SQLite type handling and creates the database and user used by the authentication fixture.
        /// </summary>
        /// <returns>The initialized fixture, which owns its temporary database.</returns>
        public static async Task<AuthDatabase> CreateAsync()
        {
            DapperTypeHandlers.Register();
            var fixture = new AuthDatabase();
            using var connection = fixture.CreateConnection();
            connection.Open();
            Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null));
            Assert.True(await new DbSchemaV4().ApplyAsync(connection, null, null));
            Assert.True(await new DbSchemaV8().ApplyAsync(connection, null, null));
            fixture.User.PasswordHash = new PasswordHashService().HashPassword(fixture.User, "password");
            await fixture.Users.InsertAsync(fixture.User);
            await new UserTwoFactorMethodRepository(fixture).InsertAsync(new UserTwoFactorMethod { UserId = fixture.User.Id, MethodType = TwoFactorMethodType.AuthenticatorApp, IsEnabled = true, IsConfirmed = true, SecretEncrypted = TotpSecret });
            await fixture.Recovery.InsertAsync(new UserRecoveryCode { UserId = fixture.User.Id, CodeHash = "recovery" });
            return fixture;
        }
        /// <summary>
        /// Persists a two-factor login challenge associated with the fixture user's current security stamp.
        /// </summary>
        /// <returns>The newly persisted challenge.</returns>
        public async Task<UserLoginChallenge> CreateChallengeAsync()
        {
            var challenge = new UserLoginChallenge { UserId = User.Id, SecurityStamp = User.SecurityStamp, ChallengeTokenHash = Guid.NewGuid().ToString(), MethodType = TwoFactorMethodType.AuthenticatorApp, ExpiresUtc = DateTime.UtcNow.AddMinutes(5) };
            await Challenges.InsertAsync(challenge, TestContext.Current.CancellationToken);
            return challenge;
        }
        /// <summary>
        /// Removes the temporary database used by the fixture.
        /// </summary>
        public void Dispose() => File.Delete(_path);
        /// <summary>
        /// Lets a test intercept hashing without making the plaintext fixture values harder to query.
        /// </summary>
        /// <param name="fixture">Fixture providing the optional callback before hashing.</param>
        private sealed class PlainHash(AuthDatabase fixture) : IAuthenticationHashService { /** <summary> Invokes the fixture's timing hook before returning the input value. </summary> <param name="value">Secret value used in the fixture.</param> <returns>The unchanged fixture input.</returns> */ public string HashSecret(string value) { fixture.BeforeHash?.Invoke(value); return value; } }
        /// <summary>
        /// Wraps user repository reads with a test hook used to coordinate concurrent changes.
        /// </summary>
        /// <param name="fixture">Fixture providing stored users and the read callback.</param>
        private sealed class UserReadTiming(AuthDatabase fixture) : IUserRepository
        {
            /// <summary>
            /// Reads the user from the fixture database, then invokes the timing hook.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Matching user from the repository, or null if absent.</returns>
            public async Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            {
                var user = await fixture.Users.GetByIdAsync(id, cancellationToken);
                fixture.AfterUserRead?.Invoke();
                return user;
            }
            /// <summary>
            /// Delegates insertion to the fixture's database-backed user repository.
            /// </summary>
            /// <param name="user">User record.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository inserted the user.</returns>
            public Task<bool> InsertAsync(User user, CancellationToken cancellationToken = default) => fixture.Users.InsertAsync(user, cancellationToken);
            /// <summary>
            /// Queries the fixture database for a normalized login name.
            /// </summary>
            /// <param name="name">Normalized login name to match.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Matching account, or null if absent.</returns>
            public Task<User?> GetByNormalizedNameAsync(string name, CancellationToken cancellationToken = default) => fixture.Users.GetByNormalizedNameAsync(name, cancellationToken);
            /// <summary>
            /// Queries the fixture database for a normalized email address.
            /// </summary>
            /// <param name="email">Normalized email address to match.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Matching account, or null if absent.</returns>
            public Task<User?> GetByNormalizedEmailAsync(string email, CancellationToken cancellationToken = default) => fixture.Users.GetByNormalizedEmailAsync(email, cancellationToken);
            /// <summary>
            /// Delegates user enumeration to the fixture repository.
            /// </summary>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Users currently persisted in the fixture database.</returns>
            public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => fixture.Users.GetAllAsync(cancellationToken);
            /// <summary>
            /// Delegates the user update to the fixture database.
            /// </summary>
            /// <param name="user">User record.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository applied the update.</returns>
            public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => fixture.Users.UpdateAsync(user, cancellationToken);
            /// <summary>
            /// Delegates account deletion to the fixture database.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository deleted the matching user.</returns>
            public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => fixture.Users.DeleteAsync(id, cancellationToken);
            /// <summary>
            /// Delegates recording a failed sign-in to the repository's security-stamp check.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="stamp">Expected account security stamp.</param>
            /// <param name="max">Failed attempt count that triggers a lock.</param>
            /// <param name="until">UTC timestamp through which the account remains locked.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository accepted the expected account version.</returns>
            public Task<bool> RecordPasswordFailureAsync(Guid id, string stamp, int max, DateTime until, CancellationToken cancellationToken = default) => fixture.Users.RecordPasswordFailureAsync(id, stamp, max, until, cancellationToken);
            /// <summary>
            /// Delegates recording a successful sign-in step to the fixture database.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="stamp">Expected account security stamp.</param>
            /// <param name="complete">Whether the authentication flow has completed.</param>
            /// <param name="twoFactor">Whether a second factor was used.</param>
            /// <param name="ip">Optional client address to record.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository accepted the expected account version.</returns>
            public Task<bool> RecordAuthenticationSuccessAsync(Guid id, string stamp, bool complete, bool twoFactor, string? ip, CancellationToken cancellationToken = default) => fixture.Users.RecordAuthenticationSuccessAsync(id, stamp, complete, twoFactor, ip, cancellationToken);
            /// <summary>
            /// Submits a conditional password hash and stamp update to the fixture database.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="stamp">Expected account security stamp.</param>
            /// <param name="passwordHash">Replacement password hash.</param>
            /// <param name="newStamp">Replacement security stamp.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository accepted the expected account version.</returns>
            public Task<bool> TryChangePasswordAsync(Guid id, string stamp, string passwordHash, string newStamp, CancellationToken cancellationToken = default) => fixture.Users.TryChangePasswordAsync(id, stamp, passwordHash, newStamp, cancellationToken);
            /// <summary>
            /// Submits the account lock change to the fixture database's concurrency check.
            /// </summary>
            /// <param name="id">Internal record ID to match.</param>
            /// <param name="stamp">Expected account security stamp.</param>
            /// <param name="locked">Whether to lock the account.</param>
            /// <param name="until">Optional UTC lock expiry.</param>
            /// <param name="newStamp">Replacement security stamp.</param>
            /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
            /// <returns>Whether the repository accepted the expected account version.</returns>
            public Task<bool> TrySetLockStateAsync(Guid id, string stamp, bool locked, DateTime? until, string newStamp, CancellationToken cancellationToken = default) => fixture.Users.TrySetLockStateAsync(id, stamp, locked, until, newStamp, cancellationToken);
        }
        /// <summary>
        /// Runs password verification with a fixture hook for arranging updates while verification is in flight.
        /// </summary>
        /// <param name="fixture">Fixture holding the optional password-verification callback.</param>
        private sealed class Passwords(AuthDatabase fixture) : IPasswordHashService
        {
            /// <summary>
            /// Production password hashing service used after the concurrency hook runs.
            /// </summary>
            private readonly PasswordHashService _passwords = new();
            /// <summary>
            /// Delegates fixture password hashing to the production hasher.
            /// </summary>
            /// <param name="user">Account passed to the production password service.</param>
            /// <param name="password">Password to convert to a stored representation.</param>
            /// <returns>Hash created by the production service.</returns>
            public string HashPassword(User user, string password) => _passwords.HashPassword(user, password);
            /// <summary>
            /// Runs the verification timing hook before checking the password with the production verifier.
            /// </summary>
            /// <param name="user">Account passed to the production password service.</param>
            /// <param name="password">Password to verify against the account.</param>
            /// <returns>True when the supplied password matches the stored hash, otherwise false.</returns>
            public bool VerifyPassword(User user, string password) { fixture.BeforePasswordVerification?.Invoke(); return _passwords.VerifyPassword(user, password); }
        }
        /// <summary>
        /// Uses identity transformations for fixture secrets so the tests can control persisted values directly.
        /// </summary>
        private sealed class PlainProtector : IAuthenticationSecretProtector { /** <summary> Leaves the controlled fixture secret in plaintext. </summary> <param name="value">Fixture value received by the protector.</param> <returns>The supplied string without alteration.</returns> */ public string Protect(string value) => value; /** <summary> Returns the plaintext value stored by the fixture protector. </summary> <param name="value">Fixture value received by the protector.</param> <returns>The supplied string without alteration.</returns> */ public string Unprotect(string value) => value; }
        /// <summary>
        /// Completes test code delivery without contacting an email or SMS transport.
        /// </summary>
        private sealed class NoDelivery : IOneTimeCodeSender { /** <summary> Completes the requested delivery without contacting an external transport. </summary> <param name="email">Email address supplied as the delivery destination.</param> <param name="code">One-time code provided by the service.</param> <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param> */ public Task SendEmailCodeAsync(string email, string code, CancellationToken cancellationToken = default) => Task.CompletedTask; /** <summary> Completes the requested delivery without contacting an external transport. </summary> <param name="phoneNumber">Phone number supplied as the delivery destination.</param> <param name="code">One-time code provided by the service.</param> <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param> */ public Task SendSmsCodeAsync(string phoneNumber, string code, CancellationToken cancellationToken = default) => Task.CompletedTask; }
        /// <summary>
        /// Stands in for QR generation in tests that do not need an actual QR image.
        /// </summary>
        private sealed class NoQr : IQrCodeService { /** <summary> Supplies an empty image value because the challenge tests do not render a QR code. </summary> <param name="text">Payload supplied for the unused QR image.</param> <returns>An empty string.</returns> */ public string GeneratePngBase64(string text) => ""; }
    }
}

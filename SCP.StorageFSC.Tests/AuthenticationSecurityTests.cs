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

public sealed class AuthenticationSecurityTests
{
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

    [Fact]
    public async Task ChallengeCompletion_RechecksPersistedExpiryBeforeConsumption()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        fixture.BeforeHash = value =>
        {
            if (value != "recovery") return;
            var expired = fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken).GetAwaiter().GetResult()!;
            expired.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            fixture.Challenges.UpdateAsync(expired, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        };
        var result = await fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "recovery"), TestContext.Current.CancellationToken);
        Assert.Equal(TwoFactorVerifyStatus.InvalidChallenge, result.Status);
    }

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

    private sealed class DenyAuthorization : ITenantAuthorizationService
    {
        public CurrentTenantContext GetRequiredCurrentTenant() => throw new TenantAccessDeniedException("Denied");
        public void DemandAuthenticated() => throw new TenantAccessDeniedException("Denied");
        public void DemandAdmin() => throw new TenantAccessDeniedException("Denied");
        public void DemandPermission(TenantPermission permission) => throw new TenantAccessDeniedException("Denied");
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) => throw new TenantAccessDeniedException("Denied");
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default) => throw new TenantAccessDeniedException("Denied");
    }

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

    [Fact]
    public async Task ConcurrentIncorrectPasswords_AccumulateFailedAttempts()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        using var barrier = new Barrier(2);
        fixture.BeforePasswordVerification = () => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => fixture.Service.LoginAsync(new LoginRequest { Login = "user", Password = "wrong" }, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));
        Assert.All(results, result => Assert.Equal(AuthLoginStatus.InvalidCredentials, result.Status));
        Assert.Equal(2, (await fixture.Users.GetByIdAsync(fixture.User.Id, TestContext.Current.CancellationToken))!.FailedLoginCount);
    }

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

    [Fact]
    public async Task ConcurrentIncorrectRecoveryCodes_AccumulateFailedAttempts()
    {
        using var fixture = await AuthDatabase.CreateAsync();
        var challenge = await fixture.CreateChallengeAsync();
        using var barrier = new Barrier(2);
        fixture.BeforeHash = value => { if (value == "wrong") Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10))); };
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => fixture.Service.VerifyRecoveryCodeAsync(Request(challenge, "wrong"), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)));
        Assert.All(attempts, result => Assert.Equal(TwoFactorVerifyStatus.InvalidCode, result.Status));
        Assert.Equal(2, (await fixture.Challenges.GetByIdAsync(challenge.Id, TestContext.Current.CancellationToken))!.FailedAttemptCount);
    }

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

    private static VerifyTwoFactorRequest Request(UserLoginChallenge challenge, string code) => new() { ChallengeToken = challenge.ChallengeTokenHash, Code = code };

    internal sealed class AuthDatabase : IDbConnectionFactory, IDisposable
    {
        private const string TotpSecret = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"auth-security-{Guid.NewGuid():N}.db");
        public User User { get; } = new() { Name = "user", NormalizedName = "USER", PasswordHash = "hash" };
        public UserRepository Users => new(this);
        public UserLoginChallengeRepository Challenges => new(this);
        public UserRecoveryCodeRepository Recovery => new(this);
        public Action<string>? BeforeHash { get; set; }
        public Action? BeforePasswordVerification { get; set; }
        public Action? AfterUserRead { get; set; }
        public IAuthenticationHashService Hash => new PlainHash(this);
        public string AuthenticatorCode => new Totp(Base32Encoding.ToBytes(TotpSecret)).ComputeTotp();
        public AuthenticationService Service => new(new UserReadTiming(this), new UserTwoFactorMethodRepository(this), new UserTwoFactorChallengeRepository(this), Challenges, Recovery, new UserRoleRepository(this), new Passwords(this), Hash, new PlainProtector(), new TotpService(Options.Create(new TotpOptions())), new NoDelivery(), new NoQr());
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={_path};Pooling=False");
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
        public async Task<UserLoginChallenge> CreateChallengeAsync()
        {
            var challenge = new UserLoginChallenge { UserId = User.Id, SecurityStamp = User.SecurityStamp, ChallengeTokenHash = Guid.NewGuid().ToString(), MethodType = TwoFactorMethodType.AuthenticatorApp, ExpiresUtc = DateTime.UtcNow.AddMinutes(5) };
            await Challenges.InsertAsync(challenge, TestContext.Current.CancellationToken);
            return challenge;
        }
        public void Dispose() => File.Delete(_path);
        private sealed class PlainHash(AuthDatabase fixture) : IAuthenticationHashService { public string HashSecret(string value) { fixture.BeforeHash?.Invoke(value); return value; } }
        private sealed class UserReadTiming(AuthDatabase fixture) : IUserRepository
        {
            public async Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            {
                var user = await fixture.Users.GetByIdAsync(id, cancellationToken);
                fixture.AfterUserRead?.Invoke();
                return user;
            }
            public Task<bool> InsertAsync(User user, CancellationToken cancellationToken = default) => fixture.Users.InsertAsync(user, cancellationToken);
            public Task<User?> GetByNormalizedNameAsync(string name, CancellationToken cancellationToken = default) => fixture.Users.GetByNormalizedNameAsync(name, cancellationToken);
            public Task<User?> GetByNormalizedEmailAsync(string email, CancellationToken cancellationToken = default) => fixture.Users.GetByNormalizedEmailAsync(email, cancellationToken);
            public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => fixture.Users.GetAllAsync(cancellationToken);
            public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => fixture.Users.UpdateAsync(user, cancellationToken);
            public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => fixture.Users.DeleteAsync(id, cancellationToken);
            public Task<bool> RecordPasswordFailureAsync(Guid id, string stamp, int max, DateTime until, CancellationToken cancellationToken = default) => fixture.Users.RecordPasswordFailureAsync(id, stamp, max, until, cancellationToken);
            public Task<bool> RecordAuthenticationSuccessAsync(Guid id, string stamp, bool complete, bool twoFactor, string? ip, CancellationToken cancellationToken = default) => fixture.Users.RecordAuthenticationSuccessAsync(id, stamp, complete, twoFactor, ip, cancellationToken);
            public Task<bool> TryChangePasswordAsync(Guid id, string stamp, string passwordHash, string newStamp, CancellationToken cancellationToken = default) => fixture.Users.TryChangePasswordAsync(id, stamp, passwordHash, newStamp, cancellationToken);
            public Task<bool> TrySetLockStateAsync(Guid id, string stamp, bool locked, DateTime? until, string newStamp, CancellationToken cancellationToken = default) => fixture.Users.TrySetLockStateAsync(id, stamp, locked, until, newStamp, cancellationToken);
        }
        private sealed class Passwords(AuthDatabase fixture) : IPasswordHashService
        {
            private readonly PasswordHashService _passwords = new();
            public string HashPassword(User user, string password) => _passwords.HashPassword(user, password);
            public bool VerifyPassword(User user, string password) { fixture.BeforePasswordVerification?.Invoke(); return _passwords.VerifyPassword(user, password); }
        }
        private sealed class PlainProtector : IAuthenticationSecretProtector { public string Protect(string value) => value; public string Unprotect(string value) => value; }
        private sealed class NoDelivery : IOneTimeCodeSender { public Task SendEmailCodeAsync(string email, string code, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task SendSmsCodeAsync(string phoneNumber, string code, CancellationToken cancellationToken = default) => Task.CompletedTask; }
        private sealed class NoQr : IQrCodeService { public string GeneratePngBase64(string text) => ""; }
    }
}

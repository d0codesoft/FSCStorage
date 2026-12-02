// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Security;
using scp.filestorage.Security;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises tenant-context creation for API tokens and web users across active tenants, scopes, and administrative selection.
/// </summary>
public sealed class ApiTokenAuthenticationMiddlewareTests
{
    /// <summary>
    /// Verifies that possession of a tenant token does not populate the request context for an inactive tenant.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenTenantIsInactive_DoesNotCreateTenantContext()
    {
        var tenant = CreateTenant();
        tenant.IsActive = false;
        var tokenId = Guid.NewGuid();
        var context = CreateContext(CreatePrincipal(tokenId, tenant.Id, isAdmin: false, scopes: ["read"]));
        await CreateMiddleware(_ => { }).InvokeAsync(context, new InMemoryTenantRepository(tenant), new InMemoryApiTokenRepository(CreateToken(tokenId, Guid.NewGuid(), tenant.Id, isAdmin: false)));
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Verifies that a scoped request continues without a tenant context when its non-admin token has no tenant claim.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenNonAdminPrincipalWithoutTenantClaim_DoesNotCreateTenantContext()
    {
        var tenants = new InMemoryTenantRepository();
        var tokens = new InMemoryApiTokenRepository();
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(Guid.NewGuid(), tenantId: null, isAdmin: false));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Verifies that a tenant-scoped token sets the internal and external tenant IDs and its file permissions on the request context.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenNonAdminPrincipalWithTenantClaim_CreatesTenantContext()
    {
        var tenant = CreateTenant();
        var tokenId = Guid.NewGuid();
        var token = CreateToken(tokenId, Guid.NewGuid(), tenant.Id, isAdmin: false);
        var tenants = new InMemoryTenantRepository(tenant);
        var tokens = new InMemoryApiTokenRepository(token);
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(tokenId, tenant.Id, isAdmin: false, scopes: ["read", "write", "delete"]));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);

        var current = Assert.IsType<CurrentTenantContext>(
            context.Items[TenantContextConstants.CurrentTenantContextItemName]);
        Assert.Equal(tenant.Id, current.TenantId);
        Assert.Equal(tenant.ExternalTenantId, current.TenantGuid);
        Assert.False(current.IsAdmin);
        Assert.True(current.CanRead);
        Assert.True(current.CanWrite);
        Assert.True(current.CanDelete);
    }

    /// <summary>
    /// Verifies that administrator requests continue without a tenant context when no target tenant header is present.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenAdminPrincipalWithoutTenantHeader_DoesNotCreateTenantContext()
    {
        var tokenId = Guid.NewGuid();
        var tenants = new InMemoryTenantRepository();
        var tokens = new InMemoryApiTokenRepository(CreateToken(tokenId, Guid.NewGuid(), tenantId: null, isAdmin: true));
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(tokenId, tenantId: null, isAdmin: true, scopes: ["admin"]));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Verifies that the administrator target header resolves both tenant IDs and preserves the admin flag.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenAdminPrincipalWithTenantHeader_CreatesContextForRequestedTenant()
    {
        var tenant = CreateTenant();
        var tokenId = Guid.NewGuid();
        var token = CreateToken(tokenId, Guid.NewGuid(), tenantId: null, isAdmin: true);
        var tenants = new InMemoryTenantRepository(tenant);
        var tokens = new InMemoryApiTokenRepository(token);
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(tokenId, tenantId: null, isAdmin: true, scopes: ["admin"]), tenant.ExternalTenantId);

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);

        var current = Assert.IsType<CurrentTenantContext>(
            context.Items[TenantContextConstants.CurrentTenantContextItemName]);
        Assert.Equal(tenant.Id, current.TenantId);
        Assert.Equal(tenant.ExternalTenantId, current.TenantGuid);
        Assert.True(current.IsAdmin);
    }

    /// <summary>
    /// Verifies that the web administrator role leaves API-token tenant selection to the rest of the pipeline.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenWebUserPrincipalWithAdminRole_DoesNotCreateTenantContext()
    {
        var tenants = new InMemoryTenantRepository();
        var tokens = new InMemoryApiTokenRepository();
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(
            Guid.NewGuid(),
            tenantId: null,
            isAdmin: true,
            authType: AuthType.WebApp,
            scopes: ["admin"]));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Verifies that a web user's tenant claim is ignored by the API-token middleware.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenWebUserPrincipalWithTenantClaim_DoesNotCreateTenantContext()
    {
        var tenant = CreateTenant();
        var tenants = new InMemoryTenantRepository(tenant);
        var tokens = new InMemoryApiTokenRepository();
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(
            Guid.NewGuid(),
            tenant.Id,
            isAdmin: false,
            authType: AuthType.WebApp,
            scopes: ["files.read"]));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Verifies that a web request with no tenant claim passes through without an API-token tenant context.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenWebUserPrincipalWithoutTenantClaim_DoesNotCreateTenantContext()
    {
        var userId = Guid.NewGuid();
        var tenant = CreateTenant(userId);
        var token = CreateToken(Guid.NewGuid(), userId, tenant.Id, isAdmin: false);
        var tenants = new InMemoryTenantRepository(tenant);
        var tokens = new InMemoryApiTokenRepository(token);
        var nextCalled = false;
        var sut = CreateMiddleware(_ => nextCalled = true);
        var context = CreateContext(CreatePrincipal(
            userId,
            tenantId: null,
            isAdmin: false,
            authType: AuthType.WebApp,
            scopes: ["files.read"]));

        await sut.InvokeAsync(context, tenants, tokens);

        Assert.True(nextCalled);
        Assert.Null(context.Items[TenantContextConstants.CurrentTenantContextItemName]);
    }

    /// <summary>
    /// Creates the tenant-context middleware with a test callback for observing the next pipeline step.
    /// </summary>
    /// <param name="onNext">Callback invoked after the middleware processes the request.</param>
    /// <returns>Middleware instance with a no-op logger.</returns>
    private static ApiTokenAuthenticationMiddleware CreateMiddleware(Action<HttpContext> onNext)
    {
        return new ApiTokenAuthenticationMiddleware(
            context =>
            {
                onNext(context);
                return Task.CompletedTask;
            },
            NullLogger<ApiTokenAuthenticationMiddleware>.Instance);
    }

    /// <summary>
    /// Builds a file API request with the principal and optional tenant selection header used in the test.
    /// </summary>
    /// <param name="user">Principal attached to the request.</param>
    /// <param name="tenantGuid">Public tenant ID to send in the selection header, or null to omit it.</param>
    /// <returns>HTTP context ready for the middleware.</returns>
    private static DefaultHttpContext CreateContext(ClaimsPrincipal user, Guid? tenantGuid = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/file";
        context.User = user;

        if (tenantGuid.HasValue)
            context.Request.Headers["X-Tenant-Id"] = tenantGuid.Value.ToString();

        return context;
    }

    /// <summary>
    /// Builds the identity whose authentication type, tenant claim, roles, and scopes the middleware evaluates.
    /// </summary>
    /// <param name="tokenId">ID written to the name-identifier claim.</param>
    /// <param name="tenantId">Internal tenant ID to claim, if any.</param>
    /// <param name="isAdmin">Whether the principal has the admin role.</param>
    /// <param name="authType">Authentication type assigned to the principal, defaulting to API token.</param>
    /// <param name="scopes">Values written as individual scope claims.</param>
    /// <returns>Authenticated test principal.</returns>
    private static ClaimsPrincipal CreatePrincipal(
        Guid tokenId,
        Guid? tenantId,
        bool isAdmin,
        string authType = AuthType.ApiToken,
        params string[] scopes)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, tokenId.ToString()),
            new(ClaimTypes.Name, isAdmin ? "Admin" : "Tenant"),
            new("auth_type", authType)
        };

        if (tenantId.HasValue)
            claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));

        if (isAdmin)
            claims.Add(new Claim(ClaimTypes.Role, "Admin"));

        foreach (var scope in scopes)
            claims.Add(new Claim("scope", scope));

        var identity = new ClaimsIdentity(claims, authType == AuthType.WebApp ? "FscCookie" : "ApiKey");
        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// Creates an active test tenant with generated internal and public IDs.
    /// </summary>
    /// <param name="userId">Owner ID to assign, or null to generate one.</param>
    /// <returns>Tenant record ready to add to the fixture repository.</returns>
    private static Tenant CreateTenant(Guid? userId = null)
    {
        return new Tenant
        {
            Id = Guid.NewGuid(),
            UserId = userId ?? Guid.NewGuid(),
            ExternalTenantId = Guid.NewGuid(),
            Name = "Test tenant",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Creates an active test token with read access and the requested tenant and administrative status.
    /// </summary>
    /// <param name="tokenId">ID matching the principal's name identifier.</param>
    /// <param name="userId">User who owns the token.</param>
    /// <param name="tenantId">Internal tenant ID to assign, if the token is scoped to a tenant.</param>
    /// <param name="isAdmin">Whether the token has administrator access.</param>
    /// <returns>Token record ready to add to the fixture repository.</returns>
    private static ApiToken CreateToken(Guid tokenId, Guid userId, Guid? tenantId, bool isAdmin)
    {
        return new ApiToken
        {
            Id = tokenId,
            UserId = userId,
            TenantId = tenantId,
            Name = "Test token",
            TokenHash = "hash",
            TokenPrefix = "prefix",
            IsActive = true,
            IsAdmin = isAdmin,
            CanRead = true,
            CreatedUtc = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Keeps tenant records available to tenant access tests without opening a database.
    /// </summary>
    private sealed class InMemoryTenantRepository : ITenantRepository
    {
        /// <summary>
        /// Fixture collection of tenant rows.
        /// </summary>
        private readonly List<Tenant> _tenants;

        /// <summary>
        /// Initializes the in-memory tenant repository with records for the test.
        /// </summary>
        /// <param name="tenants">Tenant rows made available for lookup.</param>
        public InMemoryTenantRepository(params Tenant[] tenants)
        {
            _tenants = tenants.ToList();
        }

        /// <summary>
        /// Adds the tenant to the in-memory fixture.
        /// </summary>
        /// <param name="tenant">Tenant record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True because the fixture appends the tenant without a uniqueness check.</returns>
        public Task<bool> InsertAsync(Tenant tenant, CancellationToken cancellationToken = default)
        {
            _tenants.Add(tenant);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Finds a fixture tenant by internal ID.
        /// </summary>
        /// <param name="id">Internal ID of the tenant.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching tenant in the fixture, or null when there is no match.</returns>
        public Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.FirstOrDefault(tenant => tenant.Id == id));
        }

        /// <summary>
        /// Finds a fixture tenant by public ID.
        /// </summary>
        /// <param name="tenantGuid">Public ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching tenant in the fixture, or null when there is no match.</returns>
        public Task<Tenant?> GetByGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.FirstOrDefault(tenant => tenant.ExternalTenantId == tenantGuid));
        }

        /// <summary>
        /// Finds a fixture tenant for the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The earliest matching record by creation time and then ID, or null when none exists.</returns>
        public Task<Tenant?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.OrderBy(tenant => tenant.CreatedUtc).ThenBy(tenant => tenant.Id).FirstOrDefault(tenant => tenant.UserId == userId));
        }

        /// <summary>
        /// Lists the tenant records belonging to the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<Tenant>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Tenant>>(_tenants.Where(tenant => tenant.UserId == userId).ToList());
        }

        /// <summary>
        /// Finds a fixture tenant by name.
        /// </summary>
        /// <param name="name">Name to match exactly.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching tenant in the fixture, or null when there is no match.</returns>
        public Task<Tenant?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.FirstOrDefault(tenant => tenant.Name == name));
        }

        /// <summary>
        /// Lists the tenant records currently in the fixture.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<Tenant>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Tenant>>(_tenants.ToList());
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture tenant.
        /// </summary>
        /// <param name="tenant">Tenant record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested tenant ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateAsync(Tenant tenant, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.Any(item => item.Id == tenant.Id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture tenant.
        /// </summary>
        /// <param name="tenantId">Internal ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested tenant ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RecalculateTotalSizeBytesAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.Any(item => item.Id == tenantId));
        }

        /// <summary>
        /// Reports the number of tenants for the bulk recalculation call without performing a usage calculation.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The number of records in the fixture.</returns>
        public Task<int> RecalculateAllTotalSizeBytesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.Count);
        }

        /// <summary>
        /// Removes fixture tenant records with the specified ID.
        /// </summary>
        /// <param name="id">Internal ID of the tenant.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if at least one record was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tenants.RemoveAll(tenant => tenant.Id == id) > 0);
        }
    }

    /// <summary>
    /// Keeps test API tokens available for lookup and scoped token operations in memory.
    /// </summary>
    private sealed class InMemoryApiTokenRepository : IApiTokenRepository
    {
        /// <summary>
        /// Fixture collection of API token records.
        /// </summary>
        private readonly List<ApiToken> _tokens;

        /// <summary>
        /// Initializes the in-memory token repository with records corresponding to the request principals.
        /// </summary>
        /// <param name="tokens">Token rows made available for lookup.</param>
        public InMemoryApiTokenRepository(params ApiToken[] tokens)
        {
            _tokens = tokens.ToList();
        }

        /// <summary>
        /// Adds the token to the in-memory fixture.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The supplied token's ID.</returns>
        public Task<Guid> InsertAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            _tokens.Add(token);
            return Task.FromResult(token.Id);
        }

        /// <summary>
        /// Finds a fixture token by internal ID.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching token in the fixture, or null when there is no match.</returns>
        public Task<ApiToken?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.FirstOrDefault(token => token.Id == id));
        }

        /// <summary>
        /// Finds a fixture token by stored hash.
        /// </summary>
        /// <param name="tokenHash">Stored token hash to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching token in the fixture, or null when there is no match.</returns>
        public Task<ApiToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.FirstOrDefault(token => token.TokenHash == tokenHash));
        }

        /// <summary>
        /// Finds a fixture token for the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The earliest matching record by creation time and then ID, or null when none exists.</returns>
        public Task<ApiToken?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.OrderBy(token => token.CreatedUtc).ThenBy(token => token.Id).FirstOrDefault(token => token.UserId == userId));
        }

        /// <summary>
        /// Lists the token records belonging to the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<ApiToken>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ApiToken>>(_tokens.Where(token => token.UserId == userId).ToList());
        }

        /// <summary>
        /// Lists the token records scoped to the tenant.
        /// </summary>
        /// <param name="tenantId">Internal ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<ApiToken>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ApiToken>>(_tokens.Where(token => token.TenantId == tenantId).ToList());
        }

        /// <summary>
        /// Lists the token records matching both tenant and user.
        /// </summary>
        /// <param name="tenantId">Internal ID of the tenant being queried.</param>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<ApiToken>> GetByTenantIdAndUserIdAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ApiToken>>(_tokens.Where(token => token.TenantId == tenantId && token.UserId == userId).ToList());
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(item => item.Id == token.Id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="lastUsedUtc">Timestamp the caller requests. This fake does not update the value.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateLastUsedAsync(Guid id, DateTime lastUsedUtc, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(token => token.Id == id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateLastUsedAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(item => item.Id == token.Id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="revokedUtc">Timestamp the caller requests. This fake does not update the value.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RevokeAsync(Guid id, DateTime revokedUtc, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(token => token.Id == id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RevokeAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(item => item.Id == token.Id));
        }

        /// <summary>
        /// Removes fixture token records with the specified ID.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if at least one record was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.RemoveAll(token => token.Id == id) > 0);
        }

        /// <summary>
        /// Checks the fixture for a token with the admin flag.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if any test token has the admin flag, otherwise false.</returns>
        public Task<bool> HasAnyAdminTokenAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.Any(token => token.IsAdmin));
        }

        /// <summary>
        /// Finds a fixture token by name.
        /// </summary>
        /// <param name="name">Name to match exactly.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching token in the fixture, or null when there is no match.</returns>
        public Task<ApiToken?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_tokens.FirstOrDefault(token => token.Name == name));
        }
    }
}

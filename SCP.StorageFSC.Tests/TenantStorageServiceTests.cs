// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Data.Models;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;
using System.Security.Claims;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services.Auth;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises tenant isolation, user and token administration, and account security transitions in the storage service.
/// </summary>
public sealed class TenantStorageServiceTests
{
    /// <summary>
    /// Tenant rows available to service operations under the test principal.
    /// </summary>
    private readonly InMemoryTenantRepository _tenants = new();
    /// <summary>
    /// API token rows available to token and tenant administration operations.
    /// </summary>
    private readonly InMemoryApiTokenRepository _tokens = new();
    /// <summary>
    /// User records available to the tenant administration service and authentication tests.
    /// </summary>
    private readonly InMemoryUserRepository _users = new();
    /// <summary>
    /// Fixture repository for role assignments applied during user administration.
    /// </summary>
    private readonly InMemoryUserRoleRepository _userRoles = new();
    /// <summary>
    /// In-memory challenge state used for confirmation and verification tests.
    /// </summary>
    private readonly InMemoryUserTwoFactorChallengeRepository _twoFactorChallenges = new();
    /// <summary>
    /// Fixture repository recording enrolled factors and their activation state.
    /// </summary>
    private readonly InMemoryUserTwoFactorMethodRepository _twoFactorMethods = new();
    /// <summary>
    /// Fixture repository storing accounts' generated recovery codes.
    /// </summary>
    private readonly InMemoryUserRecoveryCodeRepository _recoveryCodes = new();
    /// <summary>
    /// Fixture repository containing the logical file links for each tenant.
    /// </summary>
    private readonly InMemoryTenantFileRepository _tenantFiles = new();
    /// <summary>
    /// Fixture repository containing the metadata for stored physical objects.
    /// </summary>
    private readonly InMemoryStoredFileRepository _storedFiles = new();
    /// <summary>
    /// Repository that captures tenant cleanup records after logical deletion.
    /// </summary>
    private readonly InMemoryDeletedTenantRepository _deletedTenants = new();
    /// <summary>
    /// HTTP context used to arrange the web user or administrator principal for the service.
    /// </summary>
    private readonly HttpContextAccessor _httpContextAccessor = new();

    /// <summary>
    /// Verifies that tenant enumeration is scoped to the authenticated nonadministrator's own tenants.
    /// </summary>
    [Fact]
    public async Task GetTenantsAsync_WhenUserIsNotAdmin_ReturnsOnlyCurrentUsersTenants()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var currentUserId = Guid.CreateVersion7();
        await _tenants.InsertAsync(new Tenant
        {
            UserId = currentUserId,
            Name = "Mine",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        }, cancellationToken);
        await _tenants.InsertAsync(new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Other",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        }, cancellationToken);

        SetCurrentUser(currentUserId, isAdmin: false);
        var sut = CreateService();

        var result = await sut.GetTenantsAsync(cancellationToken);

        var tenant = Assert.Single(result);
        Assert.Equal("Mine", tenant.Name);
        Assert.Equal(currentUserId, tenant.UserId);
    }

    /// <summary>
    /// Verifies that a nonadministrator listing tokens for a tenant only sees tokens for their own account.
    /// </summary>
    [Fact]
    public async Task GetTenantTokensAsync_WhenUserIsNotAdmin_ReturnsOnlyCurrentUsersTokens()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var currentUserId = Guid.CreateVersion7();
        var otherUserId = Guid.CreateVersion7();
        var tenant = new Tenant
        {
            UserId = currentUserId,
            Name = "Mine",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        await _tokens.InsertAsync(new ApiToken
        {
            UserId = currentUserId,
            TenantId = tenant.Id,
            Name = "Current user key",
            TokenHash = "hash1",
            TokenPrefix = "prefix1",
            IsActive = true,
            CanRead = true
        }, cancellationToken);

        await _tokens.InsertAsync(new ApiToken
        {
            UserId = otherUserId,
            TenantId = tenant.Id,
            Name = "Other user key",
            TokenHash = "hash2",
            TokenPrefix = "prefix2",
            IsActive = true,
            CanRead = true
        }, cancellationToken);

        SetCurrentUser(currentUserId, isAdmin: false);
        var sut = CreateService();

        var result = await sut.GetTenantTokensAsync(tenant.Id, cancellationToken);

        var token = Assert.Single(result);
        Assert.Equal("Current user key", token.Name);
        Assert.Equal(currentUserId, token.UserId);
    }

    /// <summary>
    /// Verifies that a tenant owner can list the tenant's active files.
    /// </summary>
    [Fact]
    public async Task GetTenantFilesAsync_WhenUserOwnsTenant_ReturnsActiveFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var currentUserId = Guid.CreateVersion7();
        var tenant = new Tenant
        {
            UserId = currentUserId,
            Name = "Mine",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        var activeStoredFile = new StoredFile
        {
            Id = Guid.CreateVersion7(),
            Sha256 = "active-hash",
            Crc32 = "active-crc",
            FileSize = 2048,
            PhysicalPath = "active.bin",
            OriginalFileName = "active.bin",
            ContentType = "application/octet-stream",
            ReferenceCount = 1,
            CreatedUtc = DateTime.UtcNow
        };
        var deletedStoredFile = new StoredFile
        {
            Id = Guid.CreateVersion7(),
            Sha256 = "deleted-hash",
            Crc32 = "deleted-crc",
            FileSize = 4096,
            PhysicalPath = "deleted.bin",
            OriginalFileName = "deleted.bin",
            IsDeleted = true,
            ReferenceCount = 1,
            CreatedUtc = DateTime.UtcNow
        };
        await _storedFiles.InsertAsync(activeStoredFile, cancellationToken);
        await _storedFiles.InsertAsync(deletedStoredFile, cancellationToken);

        await _tenantFiles.InsertAsync(new TenantFile
        {
            TenantId = tenant.Id,
            StoredFileId = activeStoredFile.Id,
            FileGuid = Guid.CreateVersion7(),
            FileName = "active.bin",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        }, cancellationToken);
        await _tenantFiles.InsertAsync(new TenantFile
        {
            TenantId = tenant.Id,
            StoredFileId = deletedStoredFile.Id,
            FileGuid = Guid.CreateVersion7(),
            FileName = "deleted.bin",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        }, cancellationToken);

        SetCurrentUser(currentUserId, isAdmin: false);
        var sut = CreateService();

        var result = await sut.GetTenantFilesAsync(tenant.Id, cancellationToken);

        var file = Assert.Single(result);
        Assert.Equal("active.bin", file.FileName);
        Assert.Equal(2048, file.FileSize);
        Assert.Equal("active-hash", file.Sha256);
    }

    /// <summary>
    /// Verifies that a user outside the tenant cannot list its files.
    /// </summary>
    [Fact]
    public async Task GetTenantFilesAsync_WhenUserDoesNotOwnTenant_ThrowsUnauthorizedAccessException()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Other",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: false);
        var sut = CreateService();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            sut.GetTenantFilesAsync(tenant.Id, cancellationToken));
    }

    /// <summary>
    /// Verifies that the administrator's user listing associates users with their respective tenants.
    /// </summary>
    [Fact]
    public async Task GetUsersWithTenantsAsync_WhenUserIsAdmin_ReturnsUsersWithTheirTenants()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var firstUser = new User
        {
            Id = Guid.CreateVersion7(),
            Name = "Alice",
            NormalizedName = "ALICE",
            PasswordHash = "hash"
        };
        var secondUser = new User
        {
            Id = Guid.CreateVersion7(),
            Name = "Bob",
            NormalizedName = "BOB",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(firstUser, cancellationToken);
        await _users.InsertAsync(secondUser, cancellationToken);

        await _tenants.InsertAsync(new Tenant
        {
            UserId = firstUser.Id,
            Name = "Alice tenant",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        }, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var result = await sut.GetUsersWithTenantsAsync(cancellationToken);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, item => item.UserName == "Alice" && item.Tenants.Count == 1);
        Assert.Contains(result, item => item.UserName == "Bob" && item.Tenants.Count == 0);
    }

    /// <summary>
    /// Verifies that editing a tenant updates its name and activation status.
    /// </summary>
    [Fact]
    public async Task UpdateTenantAsync_ChangesNameAndStatus()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Alpha",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateService();

        var result = await sut.UpdateTenantAsync(tenant.Id, new UpdateTenantRequest
        {
            Name = "Beta",
            IsActive = false
        }, cancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Beta", result!.Name);
        Assert.False(result.IsActive);
        Assert.Equal("Beta", tenant.Name);
        Assert.False(tenant.IsActive);
        Assert.NotNull(tenant.UpdatedUtc);
    }

    /// <summary>
    /// Verifies that deleting a tenant removes it from the active tenant repository.
    /// </summary>
    [Fact]
    public async Task DeleteTenantAsync_RemovesTenant()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Delete me",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateService();

        var deleted = await sut.DeleteTenantAsync(tenant.Id, cancellationToken);

        Assert.True(deleted);
        Assert.Null(await _tenants.GetByIdAsync(tenant.Id, cancellationToken));
    }

    /// <summary>
    /// Verifies that an administrator can create a tenant for an explicitly selected owner.
    /// </summary>
    [Fact]
    public async Task CreateTenantAsync_AssignsTenantToRequestedUser()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = new User
        {
            Id = Guid.CreateVersion7(),
            Name = "Owner",
            NormalizedName = "OWNER",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(owner, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);

        var sut = CreateService();

        var result = await sut.CreateTenantAsync(new CreateTenantRequest
        {
            UserId = owner.Id,
            Name = "Tenant A"
        }, cancellationToken);

        Assert.Equal(owner.Id, result.UserId);
        Assert.Equal(owner.Id, (await _tenants.GetByIdAsync(result.Id, cancellationToken))!.UserId);
    }

    /// <summary>
    /// Verifies that a token created for a tenant is owned by its assigned user.
    /// </summary>
    [Fact]
    public async Task CreateTenantApiTokenAsync_UsesTenantOwner()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = new User
        {
            Id = Guid.CreateVersion7(),
            Name = "Owner",
            NormalizedName = "OWNER",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(owner, cancellationToken);
        var tenant = new Tenant
        {
            UserId = owner.Id,
            Name = "Tenant A",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateService();

        var result = await sut.CreateTenantApiTokenAsync(tenant.Id, new CreateTenantApiTokenRequest
        {
            Name = "Tenant key",
            CanRead = true,
            CanWrite = true
        }, cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(owner.Id, result.Token.UserId);
        Assert.Equal(tenant.Id, result.Token.TenantId);
        Assert.NotEmpty(result.PlainTextToken);
    }

    /// <summary>Verifies that configuration export requires the matching active token and access to its tenant.</summary>
    [Fact]
    public async Task GetClientConfigurationTenantGuidAsync_RequiresMatchingActiveTokenAndTenantAccess()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = new User { Id = Guid.CreateVersion7(), Name = "Owner", NormalizedName = "OWNER", PasswordHash = "hash" };
        await _users.InsertAsync(owner, cancellationToken);
        var tenant = new Tenant { UserId = owner.Id, Name = "Tenant A", ExternalTenantId = Guid.CreateVersion7(), IsActive = true };
        await _tenants.InsertAsync(tenant, cancellationToken);
        var otherTenant = new Tenant { UserId = owner.Id, Name = "Tenant B", ExternalTenantId = Guid.CreateVersion7(), IsActive = true };
        await _tenants.InsertAsync(otherTenant, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var service = CreateService();
        var issued = await service.CreateTenantApiTokenAsync(tenant.Id, new CreateTenantApiTokenRequest
        {
            Name = "Client key",
            CanRead = true
        }, cancellationToken);
        Assert.NotNull(issued);
        var tokenId = issued.Token.Id;
        var secret = issued.PlainTextToken;

        Assert.Null(await service.GetClientConfigurationTenantGuidAsync(otherTenant.Id, tokenId, secret, cancellationToken));
        SetCurrentUser(owner.Id, isAdmin: false);
        Assert.Equal(tenant.ExternalTenantId, await service.GetClientConfigurationTenantGuidAsync(tenant.Id, tokenId, secret, cancellationToken));
        Assert.Null(await service.GetClientConfigurationTenantGuidAsync(tenant.Id, tokenId, "wrong-secret", cancellationToken));

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetClientConfigurationTenantGuidAsync(tenant.Id, tokenId, secret, cancellationToken));

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        Assert.True(await service.RevokeApiTokenAsync(tokenId, cancellationToken));
        Assert.Null(await service.GetClientConfigurationTenantGuidAsync(tenant.Id, tokenId, secret, cancellationToken));
    }

    /// <summary>
    /// Verifies that token deletion scoped to a tenant cannot remove another tenant's token.
    /// </summary>
    [Fact]
    public async Task DeleteTenantApiTokenAsync_WhenTokenBelongsToAnotherTenant_ReturnsFalse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Tenant A",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        var otherTenant = new Tenant
        {
            UserId = tenant.UserId,
            Name = "Tenant B",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);
        await _tenants.InsertAsync(otherTenant, cancellationToken);
        var token = new ApiToken
        {
            UserId = tenant.UserId,
            TenantId = otherTenant.Id,
            Name = "Other key",
            TokenHash = "hash",
            TokenPrefix = "prefix",
            IsActive = true
        };
        await _tokens.InsertAsync(token, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateService();

        var deleted = await sut.DeleteTenantApiTokenAsync(tenant.Id, token.Id, cancellationToken);

        Assert.False(deleted);
        Assert.NotNull(await _tokens.GetByIdAsync(token.Id, cancellationToken));
    }

    /// <summary>
    /// Verifies that removing a user also removes their tenants and persists records for deferred cleanup.
    /// </summary>
    [Fact]
    public async Task DeleteUserAsync_RemovesOwnedTenantsAndQueuesDeletedTenantRecords()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = new User
        {
            Id = Guid.CreateVersion7(),
            Name = "Owner",
            NormalizedName = "OWNER",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(owner, cancellationToken);
        await _userRoles.InsertAsync(new UserRole
        {
            UserId = Guid.CreateVersion7(),
            RoleId = scp.filestorage.Data.Models.SystemRoles.AdministratorId,
            CreatedUtc = DateTime.UtcNow
        }, cancellationToken);

        var tenant = new Tenant
        {
            UserId = owner.Id,
            Name = "Owned tenant",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);
        await _tenantFiles.InsertAsync(new TenantFile
        {
            TenantId = tenant.Id,
            StoredFileId = Guid.CreateVersion7(),
            FileGuid = Guid.CreateVersion7(),
            FileName = "file.bin",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        }, cancellationToken);
        await _storedFiles.InsertAsync(new StoredFile
        {
            Id = _tenantFiles.Items[0].StoredFileId,
            Sha256 = "hash",
            Crc32 = "crc32",
            FileSize = 1,
            PhysicalPath = "path",
            OriginalFileName = "file.bin",
            ReferenceCount = 1,
            CreatedUtc = DateTime.UtcNow
        }, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var deleted = await sut.DeleteUserAsync(owner.Id, cancellationToken);

        Assert.True(deleted);
        Assert.Null(await _users.GetByIdAsync(owner.Id, cancellationToken));
        Assert.Null(await _tenants.GetByIdAsync(tenant.Id, cancellationToken));
        Assert.Single(_deletedTenants.Items);
        // Reference counts are now maintained by the real tenant repository transaction;
        // StorageCommitRepositoryTests verifies that database behavior and rollback.
    }

    /// <summary>
    /// Verifies that updating an existing token applies the requested permissions and enabled state.
    /// </summary>
    [Fact]
    public async Task UpdateApiTokenAsync_ChangesPermissionsAndActivation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new Tenant
        {
            UserId = Guid.CreateVersion7(),
            Name = "Tenant",
            ExternalTenantId = Guid.CreateVersion7(),
            IsActive = true
        };
        await _tenants.InsertAsync(tenant, cancellationToken);

        var token = new ApiToken
        {
            UserId = Guid.CreateVersion7(),
            TenantId = tenant.Id,
            Name = "Reader",
            TokenHash = "hash",
            TokenPrefix = "prefix",
            IsActive = true,
            CanRead = true
        };
        await _tokens.InsertAsync(token, cancellationToken);

        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateService();
        var expiresUtc = DateTime.UtcNow.AddDays(7);

        var result = await sut.UpdateApiTokenAsync(token.Id, new UpdateApiTokenRequest
        {
            Name = "Writer",
            CanRead = true,
            CanWrite = true,
            CanDelete = true,
            IsAdmin = true,
            IsActive = false,
            ExpiresUtc = expiresUtc
        }, cancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Writer", result!.Name);
        Assert.True(result.CanWrite);
        Assert.True(result.CanDelete);
        Assert.True(result.IsAdmin);
        Assert.False(result.IsActive);
        Assert.Equal(expiresUtc, result.ExpiresUtc);
        Assert.NotNull(result.RevokedUtc);
    }

    /// <summary>
    /// Verifies that tenant creation requires an administrator session.
    /// </summary>
    [Fact]
    public async Task CreateTenantAsync_WhenCurrentSessionIsNotAdmin_ThrowsUnauthorizedAccessException()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: false);
        var sut = CreateService();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            sut.CreateTenantAsync(new CreateTenantRequest
            {
                Name = "Forbidden"
            }, cancellationToken));
    }

    /// <summary>
    /// Verifies that creating a user initializes password state from a temporary password and applies the requested account options.
    /// </summary>
    [Fact]
    public async Task CreateUserAsync_UsesTemporaryPasswordAndRequestedFlags()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var result = await sut.CreateUserAsync(new CreateUserRequest
        {
            Name = "Alice",
            Email = "alice@example.com",
            PhoneNumber = "+123456789",
            TemporaryPassword = "TemporaryPassword123!",
            IsActive = false,
            MustChangePassword = true
        }, cancellationToken);

        var user = await _users.GetByIdAsync(result.UserId, cancellationToken);
        Assert.NotNull(user);
        Assert.Equal("hash::TemporaryPassword123!", user.PasswordHash);
        Assert.Equal("+123456789", user.PhoneNumber);
        Assert.False(user.IsActive);
        Assert.True(user.MustChangePassword);
        Assert.NotNull(user.PasswordChangedUtc);
    }

    /// <summary>
    /// Verifies that editing account profile data preserves security state and existing audit fields.
    /// </summary>
    [Fact]
    public async Task UpdateUserProfileAsync_DoesNotChangeSecurityStateOrAuditFields()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = new User
        {
            Name = "Bob",
            NormalizedName = "BOB",
            Email = "bob@example.com",
            NormalizedEmail = "BOB@EXAMPLE.COM",
            PhoneNumber = "+111",
            PhoneNumberConfirmed = true,
            FailedLoginCount = 3,
            LastFailedLoginUtc = DateTime.UtcNow.AddDays(-2),
            LastLoginUtc = DateTime.UtcNow.AddDays(-1),
            LastLoginIpAddress = "192.0.2.10",
            TwoFactorEnabled = true,
            TwoFactorLastUsedUtc = DateTime.UtcNow.AddHours(-3),
            PasswordChangedUtc = DateTime.UtcNow.AddDays(-7),
            PasswordExpiresUtc = DateTime.UtcNow.AddDays(7),
            SecurityStamp = "original-stamp"
        };
        await _users.InsertAsync(user, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var result = await sut.UpdateUserProfileAsync(user.Id, new UpdateUserProfileRequest
        {
            Name = "Bob Updated",
            Email = "bob@example.com",
            PhoneNumber = "+222",
            ExternalUserId = "external-1",
            Comment = "note"
        }, cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(3, user.FailedLoginCount);
        Assert.NotNull(user.LastFailedLoginUtc);
        Assert.NotNull(user.LastLoginUtc);
        Assert.True(user.TwoFactorEnabled);
        Assert.NotNull(user.TwoFactorLastUsedUtc);
        Assert.NotNull(user.PasswordChangedUtc);
        Assert.NotNull(user.PasswordExpiresUtc);
        Assert.Equal("original-stamp", user.SecurityStamp);
        Assert.Equal("external-1", user.ExternalUserId);
        Assert.Equal("note", user.Comment);
    }

    /// <summary>
    /// Verifies that resetting a password updates the user's password-related security state.
    /// </summary>
    [Fact]
    public async Task ResetUserPasswordAsync_UpdatesPasswordSecurityState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = new User
        {
            Name = "Carol",
            NormalizedName = "CAROL",
            PasswordHash = "old-hash",
            SecurityStamp = "old-stamp",
            FailedLoginCount = 5,
            LastFailedLoginUtc = DateTime.UtcNow.AddMinutes(-5)
        };
        await _users.InsertAsync(user, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var changed = await sut.ResetUserPasswordAsync(user.Id, new ResetUserPasswordRequest
        {
            NewPassword = "TemporaryPassword123!",
            MustChangePassword = true
        }, cancellationToken);

        Assert.True(changed);
        Assert.Equal("hash::TemporaryPassword123!", user.PasswordHash);
        Assert.NotEqual("old-stamp", user.SecurityStamp);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Null(user.LastFailedLoginUtc);
        Assert.True(user.MustChangePassword);
        Assert.NotNull(user.PasswordChangedUtc);
    }

    /// <summary>
    /// Verifies that enabling two-factor authentication requires an active factor.
    /// </summary>
    [Fact]
    public async Task EnableUserTwoFactorAsync_WhenNoActiveMethod_ThrowsInvalidOperationException()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = new User
        {
            Name = "Diana",
            NormalizedName = "DIANA",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(user, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.EnableUserTwoFactorAsync(user.Id, cancellationToken));

        Assert.False(user.TwoFactorEnabled);
        Assert.Null(user.TwoFactorEnabledUtc);
    }

    /// <summary>
    /// Verifies that an existing active factor allows the administrator to turn on two-factor authentication.
    /// </summary>
    [Fact]
    public async Task EnableUserTwoFactorAsync_WhenActiveMethodExists_EnablesTwoFactor()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = new User
        {
            Name = "Erin",
            NormalizedName = "ERIN",
            PasswordHash = "hash"
        };
        await _users.InsertAsync(user, cancellationToken);
        await _twoFactorMethods.InsertAsync(new UserTwoFactorMethod
        {
            UserId = user.Id,
            MethodType = TwoFactorMethodType.AuthenticatorApp,
            IsEnabled = true,
            IsConfirmed = true,
            IsDefault = true,
            ConfirmedUtc = DateTime.UtcNow
        }, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sut = CreateUserService();

        var enabled = await sut.EnableUserTwoFactorAsync(user.Id, cancellationToken);

        Assert.True(enabled);
        Assert.True(user.TwoFactorEnabled);
        Assert.NotNull(user.TwoFactorEnabledUtc);
    }

    /// <summary>
    /// Verifies that a valid confirmation code verifies the address and establishes an email two-factor method.
    /// </summary>
    [Fact]
    public async Task ConfirmUserEmailAsync_WhenCodeIsValid_ConfirmsEmailAndCreatesEmailTwoFactorMethod()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = new User
        {
            Name = "Frank",
            NormalizedName = "FRANK",
            Email = "frank@example.com",
            NormalizedEmail = "FRANK@EXAMPLE.COM",
            EmailConfirmed = false,
            PasswordHash = "hash"
        };
        await _users.InsertAsync(user, cancellationToken);
        SetCurrentUser(Guid.CreateVersion7(), isAdmin: true);
        var sender = new TestOneTimeCodeSender();
        var sut = CreateUserService(sender);

        var sent = await sut.SendUserEmailConfirmationAsync(user.Id, cancellationToken);
        var confirmed = await sut.ConfirmUserEmailAsync(user.Id, sender.LastEmailCode!, cancellationToken);

        var emailMethod = await _twoFactorMethods.GetByUserAndTypeAsync(
            user.Id,
            TwoFactorMethodType.Email,
            cancellationToken);

        Assert.True(sent);
        Assert.True(confirmed);
        Assert.True(user.EmailConfirmed);
        Assert.NotNull(emailMethod);
        Assert.True(emailMethod!.IsEnabled);
        Assert.True(emailMethod.IsConfirmed);
        Assert.Equal("frank@example.com", emailMethod.Destination);
        Assert.Equal("fr***@example.com", emailMethod.MaskedDestination);
    }

    /// <summary>
    /// Constructs the tenant service with fixture repositories and the current HTTP principal.
    /// </summary>
    /// <returns>Service ready to exercise tenant and token administration.</returns>
    private TenantStorageService CreateService()
    {
        return new TenantStorageService(
            _tenants,
            _tokens,
            new ApiTokenService(_tokens, _users),
            _users,
            _tenantFiles,
            _storedFiles,
            _deletedTenants,
            _httpContextAccessor,
            NullLogger<TenantStorageService>.Instance);
    }

    /// <summary>
    /// Constructs the user administration and authentication services using the in-memory fixture.
    /// </summary>
    /// <param name="oneTimeCodeSender">Optional code sender used to observe verification delivery.</param>
    /// <returns>Storage service backed by the fixture account repositories.</returns>
    private UserStorageService CreateUserService(TestOneTimeCodeSender? oneTimeCodeSender = null)
    {
        return new UserStorageService(
            _tenants,
            _tokens,
            _users,
            _userRoles,
            _twoFactorChallenges,
            _tenantFiles,
            _storedFiles,
            _deletedTenants,
            new TestPasswordHashService(),
            _twoFactorMethods,
            _recoveryCodes,
            new TestAuthenticationHashService(),
            new FakeUserAuthenticationAuditService(),
            oneTimeCodeSender ?? new TestOneTimeCodeSender(),
            _httpContextAccessor,
            NullLogger<UserStorageService>.Instance);
    }

        /// <summary>
        /// Captures authentication audit data emitted by operations in the tenant storage service.
        /// </summary>
        private sealed class FakeUserAuthenticationAuditService : IUserAuthenticationAuditService
        {
            /// <summary>
            /// Completes the audit call without recording notifications.
            /// </summary>
            /// <param name="context">HTTP context supplied for the audit call.</param>
            /// <param name="login">Submitted login recorded by the authentication flow.</param>
            /// <param name="result">Authentication outcome passed to the audit service.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            public Task LogPasswordLoginAsync(HttpContext context, string login, LoginResult result, CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            /// <summary>
            /// Completes the audit call without recording notifications.
            /// </summary>
            /// <param name="context">HTTP context supplied for the audit call.</param>
            /// <param name="result">Authentication outcome passed to the audit service.</param>
            /// <param name="eventType">Name of the factor verification event.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            public Task LogTwoFactorAsync(HttpContext context, VerifyTwoFactorResult result, string eventType, CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            /// <summary>
            /// Builds an empty audit page using the requested pagination values.
            /// </summary>
            /// <param name="userId">Optional user filter supplied by the caller. The fake contains no notifications.</param>
            /// <param name="pageNumber">Page number copied into the response.</param>
            /// <param name="pageSize">Page size copied into the response.</param>
            /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
            /// <returns>Empty notification page with the requested page number and size.</returns>
            public Task<UserAuthenticationNotificationPageDto> GetNotificationsAsync(Guid? userId = null, int pageNumber = 1, int pageSize = 20, CancellationToken cancellationToken = default)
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

    /// <summary>
    /// Installs a web principal with the selected user ID and administrative access in the test HTTP context.
    /// </summary>
    /// <param name="userId">Account ID written in the principal.</param>
    /// <param name="isAdmin">Whether to add the administrator role and scope.</param>
    private void SetCurrentUser(Guid userId, bool isAdmin)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("auth_type", "web_user")
        };

        if (isAdmin)
            claims.Add(new Claim(ClaimTypes.Role, "Admin"));

        _httpContextAccessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "FscCookie"))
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
        private readonly List<Tenant> _items = [];

        /// <summary>
        /// Adds the tenant to the in-memory fixture.
        /// </summary>
        /// <param name="tenant">Tenant record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True because the fixture appends the tenant without a uniqueness check.</returns>
        public Task<bool> InsertAsync(Tenant tenant, CancellationToken cancellationToken = default)
        {
            _items.Add(tenant);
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
            return Task.FromResult(_items.FirstOrDefault(item => item.Id == id));
        }

        /// <summary>
        /// Finds a fixture tenant by public ID.
        /// </summary>
        /// <param name="tenantGuid">Public ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching tenant in the fixture, or null when there is no match.</returns>
        public Task<Tenant?> GetByGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.ExternalTenantId == tenantGuid));
        }

        /// <summary>
        /// Finds a fixture tenant for the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching record in the fixture list, or null when none exists.</returns>
        public Task<Tenant?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.UserId == userId));
        }

        /// <summary>
        /// Lists the tenant records belonging to the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<Tenant>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Tenant>>(_items.Where(item => item.UserId == userId).ToList());
        }

        /// <summary>
        /// Finds a fixture tenant by name.
        /// </summary>
        /// <param name="name">Name to match exactly.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching tenant in the fixture, or null when there is no match.</returns>
        public Task<Tenant?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal)));
        }

        /// <summary>
        /// Lists the tenant records currently in the fixture.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<Tenant>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Tenant>>(_items.ToList());
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture tenant.
        /// </summary>
        /// <param name="tenant">Tenant record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested tenant ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateAsync(Tenant tenant, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == tenant.Id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture tenant.
        /// </summary>
        /// <param name="tenantId">Internal ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested tenant ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RecalculateTotalSizeBytesAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == tenantId));
        }

        /// <summary>
        /// Reports the number of tenants for the bulk recalculation call without performing a usage calculation.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The number of records in the fixture.</returns>
        public Task<int> RecalculateAllTotalSizeBytesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Count);
        }

        /// <summary>
        /// Removes fixture tenant records with the specified ID.
        /// </summary>
        /// <param name="id">Internal ID of the tenant.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if at least one record was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(item => item.Id == id) > 0);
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
        private readonly List<ApiToken> _items = [];

        /// <summary>
        /// Adds the token to the in-memory fixture.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The supplied token's ID.</returns>
        public Task<Guid> InsertAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            _items.Add(token);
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
            return Task.FromResult(_items.FirstOrDefault(item => item.Id == id));
        }

        /// <summary>
        /// Finds a fixture token by stored hash.
        /// </summary>
        /// <param name="tokenHash">Stored token hash to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching token in the fixture, or null when there is no match.</returns>
        public Task<ApiToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.TokenHash == tokenHash));
        }

        /// <summary>
        /// Finds a fixture token for the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching record in the fixture list, or null when none exists.</returns>
        public Task<ApiToken?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.UserId == userId));
        }

        /// <summary>
        /// Lists the token records belonging to the user.
        /// </summary>
        /// <param name="userId">ID of the user whose records are being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<ApiToken>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ApiToken>>(_items.Where(item => item.UserId == userId).ToList());
        }

        /// <summary>
        /// Lists the token records scoped to the tenant.
        /// </summary>
        /// <param name="tenantId">Internal ID of the tenant being queried.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>A new list of matching records, which can be empty.</returns>
        public Task<IReadOnlyList<ApiToken>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ApiToken>>(_items.Where(item => item.TenantId == tenantId).ToList());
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
            return Task.FromResult<IReadOnlyList<ApiToken>>(_items.Where(item => item.TenantId == tenantId && item.UserId == userId).ToList());
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == token.Id));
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
            return Task.FromResult(_items.Any(item => item.Id == id));
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> UpdateLastUsedAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == token.Id));
        }

        /// <summary>
        /// Revokes the matching token in the fixture.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="revokedUtc">UTC timestamp recorded for the revocation.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RevokeAsync(Guid id, DateTime revokedUtc, CancellationToken cancellationToken = default)
        {
            var token = _items.FirstOrDefault(item => item.Id == id);
            if (token is null)
                return Task.FromResult(false);

            token.IsActive = false;
            token.RevokedUtc = revokedUtc;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Reports existence for the requested update without modifying the fixture token.
        /// </summary>
        /// <param name="token">Token record to store or look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True when the requested token ID exists in the fixture, otherwise false.</returns>
        public Task<bool> RevokeAsync(ApiToken token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == token.Id));
        }

        /// <summary>
        /// Removes fixture token records with the specified ID.
        /// </summary>
        /// <param name="id">Internal ID of the token.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if at least one record was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(item => item.Id == id) > 0);
        }

        /// <summary>
        /// Checks the fixture for a token with the admin flag.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>True if any test token has the admin flag, otherwise false.</returns>
        public Task<bool> HasAnyAdminTokenAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.IsAdmin));
        }

        /// <summary>
        /// Finds a fixture token by name.
        /// </summary>
        /// <param name="name">Name to match exactly.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the in-memory implementation.</param>
        /// <returns>The first matching token in the fixture, or null when there is no match.</returns>
        public Task<ApiToken?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Tracks user profiles and security state in memory for tenant administration tests.
    /// </summary>
    private sealed class InMemoryUserRepository : IUserRepository
    {
        /// <summary>
        /// Fixture collection of user records.
        /// </summary>
        private readonly List<User> _items = [];

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="passwordHash">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="newSecurityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> TryChangePasswordAsync(Guid id, string securityStamp, string passwordHash, string newSecurityStamp, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="locked">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="lockedUntilUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="newSecurityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> TrySetLockStateAsync(Guid id, string securityStamp, bool locked, DateTime? lockedUntilUtc, string newSecurityStamp, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="maxFailedAttempts">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="lockedUntilUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> RecordPasswordFailureAsync(Guid id, string securityStamp, int maxFailedAttempts, DateTime lockedUntilUtc, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="completeLogin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="twoFactorUsed">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="ipAddress">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> RecordAuthenticationSuccessAsync(Guid id, string securityStamp, bool completeLogin, bool twoFactorUsed, string? ipAddress, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Appends a user to the in-memory fixture.
        /// </summary>
        /// <param name="user">User record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(User user, CancellationToken cancellationToken = default)
        {
            _items.Add(user);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture user by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.Id == id));
        }

        /// <summary>
        /// Looks up a fixture user by normalized name.
        /// </summary>
        /// <param name="normalizedName">Normalized login name to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<User?> GetByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.NormalizedName == normalizedName));
        }

        /// <summary>
        /// Looks up a fixture user by normalized email.
        /// </summary>
        /// <param name="normalizedEmail">Normalized email address to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<User?> GetByNormalizedEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.NormalizedEmail == normalizedEmail));
        }

        /// <summary>
        /// Lists the user records currently in the fixture.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<User>>(_items.ToList());
        }

        /// <summary>
        /// Checks for an existing user ID without replacing the fixture row.
        /// </summary>
        /// <param name="user">User record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the record's ID exists, otherwise false.</returns>
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == user.Id));
        }

        /// <summary>
        /// Removes matching user records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(item => item.Id == id) > 0);
        }
    }

    /// <summary>
    /// Tracks user-role assignments in memory for administration tests.
    /// </summary>
    private sealed class InMemoryUserRoleRepository : IUserRoleRepository
    {
        /// <summary>
        /// Fixture collection of user and role associations.
        /// </summary>
        private readonly List<UserRole> _items = [];

        /// <summary>
        /// Appends a user-role association to the in-memory fixture.
        /// </summary>
        /// <param name="userRole">User and role association.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(UserRole userRole, CancellationToken cancellationToken = default)
        {
            _items.Add(userRole);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture user-role association by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<UserRole?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Id == id));

        /// <summary>
        /// Finds a recorded association for the selected user and role.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="roleId">Identifier of the requested role.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching association, or null if none exists.</returns>
        public Task<UserRole?> GetByUserIdAndRoleIdAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.UserId == userId && x.RoleId == roleId));

        /// <summary>
        /// Lists the user-role association records owned by the selected user.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<UserRole>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UserRole>>(_items.Where(x => x.UserId == userId).ToList());

        /// <summary>
        /// Supplies an empty role list without looking up the fixture associations.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>An empty list for every user.</returns>
        public Task<IReadOnlyList<Role>> GetRolesByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Role>>([]);

        /// <summary>
        /// Checks for an association between the selected user and role.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="roleId">Identifier of the requested role.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the association exists, otherwise false.</returns>
        public Task<bool> UserHasRoleAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Any(x => x.UserId == userId && x.RoleId == roleId));

        /// <summary>
        /// Removes matching user-role association records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.Id == id) > 0);

        /// <summary>
        /// Removes the associations matching both the user and role IDs.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="roleId">Identifier of the requested role.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one association was removed, otherwise false.</returns>
        public Task<bool> DeleteByUserIdAndRoleIdAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.UserId == userId && x.RoleId == roleId) > 0);

        /// <summary>
        /// Removes every role association recorded for the user.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Number of associations removed.</returns>
        public Task<int> DeleteByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.UserId == userId));
    }

    /// <summary>
    /// Keeps logical tenant file links in memory for listing and reference-count assertions.
    /// </summary>
    private sealed class InMemoryTenantFileRepository : ITenantFileRepository
    {
        /// <summary>
        /// Fixture collection of logical tenant file links.
        /// </summary>
        private readonly List<TenantFile> _items = [];
        /// <summary>
        /// Gets the fixture's current logical tenant file links for test assertions.
        /// </summary>
        public IReadOnlyList<TenantFile> Items => _items;

        /// <summary>
        /// Appends a tenant file link to the in-memory fixture.
        /// </summary>
        /// <param name="tenantFile">Logical tenant file link.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            _items.Add(tenantFile);
            return Task.FromResult(tenantFile.Id);
        }

        /// <summary>
        /// Replaces an existing tenant file link in the fixture.
        /// </summary>
        /// <param name="tenantFile">Logical tenant file link.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the existing record was replaced, or false if its ID is absent.</returns>
        public Task<bool> UpdateAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            var index = _items.FindIndex(x => x.Id == tenantFile.Id);
            if (index < 0)
                return Task.FromResult(false);

            _items[index] = tenantFile;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture tenant file link by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Id == id));

        /// <summary>
        /// Looks up a fixture tenant file link by public file ID.
        /// </summary>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByFileGuidAsync(Guid fileGuid, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.FileGuid == fileGuid));

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and external key among active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="externalKey">External key identifying a logical file.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.TenantId == tenantId && x.ExternalKey == externalKey && x.IsActive));

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and public file ID.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByTenantAndFileGuidAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.TenantId == tenantId && x.FileGuid == fileGuid));

        /// <summary>
        /// Looks up a fixture tenant file link by file name.
        /// </summary>
        /// <param name="name">Name to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.FileName == name));

        /// <summary>
        /// Lists the tenant file link records for the selected tenant, limited to active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TenantFile>>(_items.Where(x => x.TenantId == tenantId && x.IsActive).ToList());

        /// <summary>
        /// Lists the tenant file link records referencing the given physical object, limited to active rows.
        /// </summary>
        /// <param name="storedFileId">Stored file ID written to the session, or null to clear it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByStoredFileIdAsync(Guid storedFileId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TenantFile>>(_items.Where(x => x.StoredFileId == storedFileId && x.IsActive).ToList());

        /// <summary>
        /// Accepts a soft deletion without changing the fixture link.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="deletedUtc">UTC time supplied for the deletion.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True because this fake always accepts the deletion.</returns>
        public Task<bool> SoftDeleteAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        /// <summary>
        /// Removes matching tenant file link records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.Id == id) > 0);

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and external key.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="externalKey">External key identifying a logical file.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByTenantAndExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.TenantId == tenantId && x.ExternalKey == externalKey));

        /// <summary>
        /// Lists the tenant file link records for any requested tenant, limited to active rows.
        /// </summary>
        /// <param name="tenantIds">Internal IDs of the tenants whose links are requested.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByTenantIdsAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TenantFile>>(_items.Where(x => tenantIds.Contains(x.TenantId) && x.IsActive).ToList());
    }

    /// <summary>
    /// Keeps stored-file metadata in memory for tests of content lookup, references, and cleanup.
    /// </summary>
    private sealed class InMemoryStoredFileRepository : IStoredFileRepository
    {
        /// <summary>
        /// Fixture collection of physical object metadata.
        /// </summary>
        private readonly List<StoredFile> _items = [];
        /// <summary>
        /// Gets the fixture's current physical object metadata for test assertions.
        /// </summary>
        public IReadOnlyList<StoredFile> Items => _items;

        /// <summary>
        /// Appends a stored file to the in-memory fixture.
        /// </summary>
        /// <param name="file">Stored physical file metadata.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(StoredFile file, CancellationToken cancellationToken = default)
        {
            _items.Add(file);
            return Task.FromResult(file.Id);
        }

        /// <summary>
        /// Looks up a fixture stored file by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Id == id));

        /// <summary>
        /// Looks up a fixture stored file by SHA-256 fingerprint.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetBySha256Async(string sha256, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Sha256 == sha256));

        /// <summary>
        /// Looks up a fixture stored file by SHA-256 and CRC-32 fingerprints.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="crc32">CRC-32 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetByHashesAsync(string sha256, string crc32, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Sha256 == sha256 && x.Crc32 == crc32));

        /// <summary>
        /// Lists the stored file records that remain active.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<StoredFile>> GetActiveAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StoredFile>>(_items.Where(x => !x.IsDeleted).ToList());

        /// <summary>
        /// Accepts the reference increment call without changing fixture counts.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True because this fake always accepts the increment.</returns>
        public Task<bool> IncrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        /// <summary>
        /// Decrements the matching fixture object's reference count by one.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a matching object was updated, otherwise false.</returns>
        public Task<bool> DecrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
            => DecrementReferenceCountAsync(id, 1, cancellationToken);

        /// <summary>
        /// Subtracts references from the matching fixture object, clamping the count at zero.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="amount">Number of references to subtract.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a matching object was updated, otherwise false.</returns>
        public Task<bool> DecrementReferenceCountAsync(Guid id, int amount, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item is null)
                return Task.FromResult(false);

            item.ReferenceCount = Math.Max(0, item.ReferenceCount - amount);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Lists fixture files that still have metadata but no positive reference count.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of undeleted files with a reference count of zero or less.</returns>
        public Task<IReadOnlyList<StoredFile>> GetOrphanFilesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StoredFile>>(_items.Where(x => x.ReferenceCount <= 0 && !x.IsDeleted).ToList());

        /// <summary>
        /// Accepts the deletion call without marking any fixture object.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="deletedUtc">UTC time supplied for the deletion.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True because the fake does not check its stored records.</returns>
        public Task<bool> MarkDeletedAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        /// <summary>
        /// Removes matching stored file records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.Id == id) > 0);
    }

    /// <summary>
    /// Captures deferred tenant cleanup records created by lifecycle operations.
    /// </summary>
    private sealed class InMemoryDeletedTenantRepository : IDeletedTenantRepository
    {
        /// <summary>
        /// Fixture collection of deferred tenant cleanup records.
        /// </summary>
        private readonly List<DeletedTenant> _items = [];
        /// <summary>
        /// Gets the fixture's current deferred tenant cleanup records for test assertions.
        /// </summary>
        public IReadOnlyList<DeletedTenant> Items => _items;

        /// <summary>
        /// Appends a tenant cleanup marker to the in-memory fixture.
        /// </summary>
        /// <param name="deletedTenant">Deferred cleanup marker to add.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(DeletedTenant deletedTenant, CancellationToken cancellationToken = default)
        {
            _items.Add(deletedTenant);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Lists tenant deletion markers without a recorded cleanup completion time.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of pending cleanup records.</returns>
        public Task<IReadOnlyList<DeletedTenant>> GetPendingCleanupAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<DeletedTenant>>(_items.Where(x => x.CleanupCompletedUtc is null).ToList());

        /// <summary>
        /// Acknowledges cleanup completion without mutating the fixture markers.
        /// </summary>
        /// <param name="ids">IDs of deferred cleanup records to mark complete.</param>
        /// <param name="completedUtc">UTC completion timestamp supplied by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Zero because this fake does not update any marker.</returns>
        public Task<int> MarkCleanupCompletedAsync(IReadOnlyCollection<Guid> ids, DateTime completedUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    /// <summary>
    /// Uses a deterministic prefix to make password hash creation and verification observable in account tests.
    /// </summary>
    private sealed class TestPasswordHashService : IPasswordHashService
    {
        /// <summary>
        /// Produces a predictable representation for a password stored by the fixture.
        /// </summary>
        /// <param name="user">Account supplied by the caller and unused by the fixture hasher.</param>
        /// <param name="password">Password to convert to a stored representation.</param>
        /// <returns>Password prefixed with the fixture hash marker.</returns>
        public string HashPassword(User user, string password) => $"hash::{password}";
        /// <summary>
        /// Compares the supplied password against the prefixed fixture hash.
        /// </summary>
        /// <param name="user">Account whose fixture hash is compared.</param>
        /// <param name="password">Password to verify against the account.</param>
        /// <returns>True when the supplied password matches the stored hash, otherwise false.</returns>
        public bool VerifyPassword(User user, string password) => user.PasswordHash == $"hash::{password}";
    }

    /// <summary>
    /// Prefixes fixture code values so stored authentication hashes are predictable in tests.
    /// </summary>
    private sealed class TestAuthenticationHashService : IAuthenticationHashService
    {
        /// <summary>
        /// Prefixes the fixture secret so expected digests are deterministic.
        /// </summary>
        /// <param name="value">Secret value used in the fixture.</param>
        /// <returns>The input with the fixture hash prefix.</returns>
        public string HashSecret(string value) => $"hash::{value}";
    }

    /// <summary>
    /// Captures the last email and code without sending an actual message.
    /// </summary>
    private sealed class TestOneTimeCodeSender : IOneTimeCodeSender
    {
        /// <summary>
        /// Gets the destination address from the most recent simulated delivery.
        /// </summary>
        public string? LastEmail { get; private set; }
        /// <summary>
        /// Gets the code captured by the most recent simulated email delivery.
        /// </summary>
        public string? LastEmailCode { get; private set; }

        /// <summary>
        /// Records the requested email delivery for assertions without sending a message.
        /// </summary>
        /// <param name="email">Email address supplied as the delivery destination.</param>
        /// <param name="code">One-time code provided by the service.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task SendEmailCodeAsync(string email, string code, CancellationToken cancellationToken = default)
        {
            LastEmail = email;
            LastEmailCode = code;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Completes the requested delivery without contacting an external transport.
        /// </summary>
        /// <param name="phoneNumber">Phone number supplied as the delivery destination.</param>
        /// <param name="code">One-time code provided by the service.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task SendSmsCodeAsync(string phoneNumber, string code, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    /// <summary>
    /// Keeps fixture verification challenges in memory for account lifecycle operations.
    /// </summary>
    private sealed class InMemoryUserTwoFactorChallengeRepository : IUserTwoFactorChallengeRepository
    {
        /// <summary>
        /// Fixture collection of two-factor login challenges.
        /// </summary>
        private readonly List<UserTwoFactorChallenge> _items = [];

        /// <summary>
        /// Appends a two-factor challenge to the in-memory fixture.
        /// </summary>
        /// <param name="challenge">Fixture challenge record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default)
        {
            _items.Add(challenge);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture two-factor challenge by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<UserTwoFactorChallenge?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Id == id));

        /// <summary>
        /// Lists the user's unverified challenges whose expiration is still in the future.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of pending challenges for the user.</returns>
        public Task<IReadOnlyList<UserTwoFactorChallenge>> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UserTwoFactorChallenge>>(_items
                .Where(x => x.UserId == userId && x.VerifiedUtc is null && x.ExpiresUtc > DateTime.UtcNow)
                .ToList());

        /// <summary>
        /// Checks for an existing two-factor challenge ID without replacing the fixture row.
        /// </summary>
        /// <param name="challenge">Fixture challenge record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the record's ID exists, otherwise false.</returns>
        public Task<bool> UpdateAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Any(x => x.Id == challenge.Id));

        /// <summary>
        /// Removes fixture challenges at or beyond the supplied expiry threshold.
        /// </summary>
        /// <param name="utcNow">UTC time used to determine expiration.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one expired record was removed, otherwise false.</returns>
        public Task<bool> DeleteExpiredAsync(DateTime utcNow, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.ExpiresUtc <= utcNow) > 0);
    }

    /// <summary>
    /// Tracks enrolled verification methods and their enabled state in memory.
    /// </summary>
    private sealed class InMemoryUserTwoFactorMethodRepository : IUserTwoFactorMethodRepository
    {
        /// <summary>
        /// Fixture collection of enrolled second-factor methods.
        /// </summary>
        private readonly List<UserTwoFactorMethod> _items = [];

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="methodId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="methodRowVersion">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="timeStep">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="newSecurityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> TryConfirmAuthenticatorAsync(Guid userId, string securityStamp, Guid methodId, Guid methodRowVersion, long timeStep, string newSecurityStamp, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="userId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="securityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="newSecurityStamp">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> TryDisableForUserAsync(Guid userId, string securityStamp, string newSecurityStamp, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="secretEncrypted">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="timeStep">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> TryUseTimeStepAsync(Guid id, string secretEncrypted, long timeStep, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="id">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> RecordFailedAttemptAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        /// <summary>
        /// Appends a two-factor method to the in-memory fixture.
        /// </summary>
        /// <param name="method">Fixture second-factor method.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default)
        {
            _items.Add(method);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture two-factor method by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<UserTwoFactorMethod?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.Id == id));

        /// <summary>
        /// Lists the two-factor method records owned by the selected user.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<UserTwoFactorMethod>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UserTwoFactorMethod>>(_items.Where(x => x.UserId == userId).ToList());

        /// <summary>
        /// Finds a method marked as the selected user's default factor.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>First matching default method, or null if none exists.</returns>
        public Task<UserTwoFactorMethod?> GetDefaultAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.UserId == userId && x.IsDefault));

        /// <summary>
        /// Finds a second-factor method for the given user and factor type.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="methodType">Authentication factor type to look up.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>First matching method, or null if none exists.</returns>
        public Task<UserTwoFactorMethod?> GetByUserAndTypeAsync(Guid userId, TwoFactorMethodType methodType, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.UserId == userId && x.MethodType == methodType));

        /// <summary>
        /// Checks for an existing two-factor method ID without replacing the fixture row.
        /// </summary>
        /// <param name="method">Fixture second-factor method.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the record's ID exists, otherwise false.</returns>
        public Task<bool> UpdateAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Any(x => x.Id == method.Id));

        /// <summary>
        /// Removes matching two-factor method records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.Id == id) > 0);
    }

    /// <summary>
    /// Stores fixture recovery codes and supports the lifecycle operations needed by account tests.
    /// </summary>
    private sealed class InMemoryUserRecoveryCodeRepository : IUserRecoveryCodeRepository
    {
        /// <summary>
        /// Fixture collection of account recovery codes.
        /// </summary>
        private readonly List<UserRecoveryCode> _items = [];

        /// <summary>
        /// Appends a recovery code to the in-memory fixture.
        /// </summary>
        /// <param name="code">Fixture recovery code record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True after the record is added.</returns>
        public Task<bool> InsertAsync(UserRecoveryCode code, CancellationToken cancellationToken = default)
        {
            _items.Add(code);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Adds the supplied recovery code records to the fixture.
        /// </summary>
        /// <param name="codes">Recovery code records to add.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Number of records appended.</returns>
        public Task<int> InsertManyAsync(IEnumerable<UserRecoveryCode> codes, CancellationToken cancellationToken = default)
        {
            var list = codes.ToList();
            _items.AddRange(list);
            return Task.FromResult(list.Count);
        }

        /// <summary>
        /// Lists unused recovery codes for the selected account.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>New list of the user's unused codes.</returns>
        public Task<IReadOnlyList<UserRecoveryCode>> GetUnusedByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UserRecoveryCode>>(_items.Where(x => x.UserId == userId && !x.IsUsed).ToList());

        /// <summary>
        /// Looks up a fixture recovery code by user ID and unused code hash.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="codeHash">Hash of the unused code to find.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<UserRecoveryCode?> GetUnusedByHashAsync(Guid userId, string codeHash, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(x => x.UserId == userId && x.CodeHash == codeHash && !x.IsUsed));

        /// <summary>
        /// Marks the recovery code used and records its usage time and address.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="usedUtc">UTC usage timestamp to record.</param>
        /// <param name="ipAddress">Optional address recorded when the code is used.</param>
        /// <param name="userAgent">Client user agent supplied by the caller and unused by the fixture.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the fixture contained the code, otherwise false.</returns>
        public Task<bool> MarkUsedAsync(Guid id, DateTime usedUtc, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
        {
            var code = _items.FirstOrDefault(x => x.Id == id);
            if (code is null)
                return Task.FromResult(false);

            code.IsUsed = true;
            code.UsedUtc = usedUtc;
            code.UsedIpAddress = ipAddress;
            code.MarkUpdated();
            return Task.FromResult(true);
        }

        /// <summary>
        /// Removes the selected user's recovery code records.
        /// </summary>
        /// <param name="userId">ID of the user to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Number of codes removed.</returns>
        public Task<int> DeleteByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.RemoveAll(x => x.UserId == userId));
    }
}

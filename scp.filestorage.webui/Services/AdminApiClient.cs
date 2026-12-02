// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;
using System.Net.Http.Json;
using scp.filestorage.webui.Models;

namespace scp.filestorage.webui.Services
{
    /// <summary>Implements web administration requests for accounts, tenants, tokens, storage operations and settings.</summary>
    public sealed class AdminApiClient
    {
        /// <summary>Injected browser HTTP client used for administrative requests.</summary>
        private readonly HttpClient _httpClient;

        /// <summary>Initializes a new instance of the AdminApiClient class.</summary>
        /// <param name="httpClient">Injected HTTP client used to invoke the web API.</param>
        public AdminApiClient(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        /// <summary>Reads aggregate storage statistics and the bounded largest-file list for the dashboard.</summary>
        /// <param name="largestFilesLimit">Requested upper bound for the largest-file list.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Aggregate storage counts, usage and largest-file data for the dashboard.</returns>
        public async Task<StorageStatisticsViewModel> GetStorageStatisticsAsync(
            int largestFilesLimit = 25,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync(
                $"ui-api/storage/statistics?largestFilesLimit={largestFilesLimit}",
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<StorageStatisticsViewModel>(
                cancellationToken: cancellationToken)
                ?? new StorageStatisticsViewModel();
        }

        /// <summary>Lists tenants visible to the current web session.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Visible tenants, or an empty list when the response has no tenant collection.</returns>
        public async Task<IReadOnlyList<TenantViewModel>> GetTenantsAsync(CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync("ui-api/tenants", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<TenantViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Looks up one tenant by its internal administrative identifier.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Tenant metadata, or null when the resource is absent.</returns>
        public async Task<TenantViewModel?> GetTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/tenants/{tenantId}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<TenantViewModel>(
                cancellationToken: cancellationToken);
        }

        /// <summary>Requests accounts grouped with their tenants for the administration view.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Account records grouped with their tenant lists.</returns>
        public async Task<IReadOnlyList<UserTenantsViewModel>> GetUsersWithTenantsAsync(CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync("ui-api/users/tenants", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<UserTenantsViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Requests the managed account list for the administration view.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Managed account records returned by the administration endpoint.</returns>
        public async Task<IReadOnlyList<UserManagementViewModel>> GetUsersAsync(CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync("ui-api/users", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<UserManagementViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Retrieves a managed account with its profile and security information.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Managed account details, or null when the account is absent.</returns>
        public async Task<UserManagementViewModel?> GetUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/users/{userId}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<UserManagementViewModel>(
                cancellationToken: cancellationToken);
        }

        /// <summary>Creates an account with the submitted login and privilege settings.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Server representation of the new account.</returns>
        public async Task<UserManagementViewModel> CreateUserAsync(
            CreateUserRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync("ui-api/users", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<UserManagementViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Submits changes to an existing managed account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Server representation of the updated account.</returns>
        public async Task<UserManagementViewModel> UpdateUserAsync(
            Guid userId,
            UpdateUserRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"ui-api/users/{userId}", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<UserManagementViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Edits profile fields for the specified account through the profile endpoint.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Account data with the updated profile.</returns>
        public async Task<UserManagementViewModel> UpdateUserProfileAsync(
            Guid userId,
            UpdateUserProfileRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"ui-api/users/{userId}", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<UserManagementViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Enables the account through the activation endpoint.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task ActivateUserAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "activate", cancellationToken);

        /// <summary>Disables the account through the deactivation endpoint.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task DeactivateUserAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "deactivate", cancellationToken);

        /// <summary>Requests that the account be locked for sign-in.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task BlockUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync($"ui-api/users/{userId}/block", null, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Requests removal of the account's sign-in lock.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task UnblockUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync($"ui-api/users/{userId}/unblock", null, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits deletion of the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task DeleteUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.DeleteAsync($"ui-api/users/{userId}", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Resets the selected account's password using the administrative operation.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task ResetUserPasswordAsync(
            Guid userId,
            ResetUserPasswordRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/users/{userId}/password/reset",
                request,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Requests expiration of the selected account's current password.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task ExpireUserPasswordAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "password/expire", cancellationToken);

        /// <summary>Retrieves the selected user's verification settings and enrolled methods.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Enrollment and verification settings, or null when the account is absent.</returns>
        public async Task<UserTwoFactorStatusViewModel?> GetUserTwoFactorStatusAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/users/{userId}/2fa/status", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<UserTwoFactorStatusViewModel>(
                cancellationToken: cancellationToken);
        }

        /// <summary>Requests activation of two-factor verification for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task EnableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "2fa/enable", cancellationToken);

        /// <summary>Requests deactivation of two-factor verification for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task DisableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "2fa/disable", cancellationToken);

        /// <summary>Starts authenticator enrollment and retrieves the provisioning data.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Enrollment status and provisioning information returned by the service.</returns>
        public async Task<AuthenticatorSetupViewModel> SetupUserAuthenticatorAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync(
                $"ui-api/users/{userId}/2fa/setup-authenticator",
                null,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<AuthenticatorSetupViewModel>(
                cancellationToken: cancellationToken)
                ?? new AuthenticatorSetupViewModel { Status = TwoFactorSetupStatus.UserNotFound };
        }

        /// <summary>Submits the code that confirms the selected user's authenticator enrollment.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="code">Verification or recovery code provided for the selected operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task ConfirmUserAuthenticatorAsync(
            Guid userId,
            string code,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/users/{userId}/2fa/confirm-authenticator",
                new ConfirmAuthenticatorRequestModel { Code = code },
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits the preferred verification channel for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="methodType">Verification method to select as the preferred channel.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task SetUserPreferredTwoFactorMethodAsync(
            Guid userId,
            TwoFactorMethodType methodType,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/users/{userId}/2fa/set-preferred-method",
                new SetPreferredTwoFactorMethodRequestModel { PreferredTwoFactorMethod = methodType },
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits whether the account requires verification at every sign-in.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="required">Whether the account should require a two-factor challenge for every sign-in.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task SetUserTwoFactorRequiredAsync(
            Guid userId,
            bool required,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/users/{userId}/2fa/set-required-for-every-login",
                new SetTwoFactorRequiredRequestModel { Required = required },
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Requests a reset of the selected account's enrolled verification methods.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task ResetUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "2fa/reset", cancellationToken);

        /// <summary>Requests replacement codes for recovering access to the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>New recovery codes, or an empty list if the response supplies none.</returns>
        public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync(
                $"ui-api/users/{userId}/2fa/recovery-codes/regenerate",
                null,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);

            var result = await response.Content.ReadFromJsonAsync<RecoveryCodesResponse>(
                cancellationToken: cancellationToken);

            return result?.RecoveryCodes ?? [];
        }

        /// <summary>Requests a security-stamp refresh for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task RefreshUserSecurityStampAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "security-stamp/refresh", cancellationToken);

        /// <summary>Requests revocation of active web sessions for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public Task RevokeUserSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
            => PostUserActionAsync(userId, "sessions/revoke-all", cancellationToken);

        /// <summary>Fetches recorded account sign-in activity for the security view.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Account sign-in history returned by the server.</returns>
        public async Task<IReadOnlyList<UserLoginHistoryViewModel>> GetUserLoginHistoryAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/users/{userId}/login-history", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<UserLoginHistoryViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Fetches the security events exposed for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Account security events returned by the server.</returns>
        public async Task<IReadOnlyList<UserSecurityEventViewModel>> GetUserSecurityEventsAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/users/{userId}/security-events", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<UserSecurityEventViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Submits the current and replacement passwords for the active web session.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task ChangePasswordAsync(
            ChangePasswordRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync("auth/change-password", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Requests a confirmation code for the specified account's email address.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task SendUserEmailConfirmationAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync(
                $"ui-api/users/{userId}/email/send-confirmation",
                null,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits the confirmation code sent to the selected account's email address.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="code">Verification or recovery code provided for the selected operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task ConfirmUserEmailAsync(
            Guid userId,
            string code,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/users/{userId}/email/confirm",
                new ConfirmUserEmailRequestModel { Code = code },
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits a new tenant with its owner and initial settings.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Server representation of the new tenant.</returns>
        public async Task<TenantViewModel> CreateTenantAsync(
            TenantUpsertRequest request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync("ui-api/tenants", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<TenantViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Submits edits to a tenant's owner, name and availability.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Server representation of the updated tenant.</returns>
        public async Task<TenantViewModel> UpdateTenantAsync(
            Guid tenantId,
            TenantUpsertRequest request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"ui-api/tenants/{tenantId}", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<TenantViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Requests removal of a tenant through the administrative endpoint.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.DeleteAsync($"ui-api/tenants/{tenantId}", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Lists the token records scoped to the selected tenant.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Token metadata for the requested tenant, without plaintext credentials.</returns>
        public async Task<IReadOnlyList<ApiTokenViewModel>> GetTenantTokensAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/tenants/{tenantId}/api-tokens", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<ApiTokenViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Requests the CLI configuration attachment for a selected tenant token.</summary>
        /// <param name="tenantId">Tenant that owns the selected token.</param>
        /// <param name="tokenId">Identifier of the token selected for export.</param>
        /// <param name="apiToken">Full token supplied to the server over HTTPS.</param>
        /// <returns>The JSON attachment bytes supplied by the server.</returns>
        public async Task<byte[]> DownloadClientConfigurationAsync(Guid tenantId, Guid tokenId, string apiToken)
        {
            using var response = await _httpClient.PostAsJsonAsync($"ui-api/tenants/{tenantId}/api-tokens/{tokenId}/client-config", new { apiToken });
            await EnsureSuccessAsync(response, CancellationToken.None);
            return await response.Content.ReadAsByteArrayAsync();
        }

        /// <summary>Lists files belonging to the selected tenant through the web management endpoint.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Logical file metadata for the requested tenant.</returns>
        public async Task<IReadOnlyList<StoredTenantFileViewModel>> GetTenantFilesAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/tenants/{tenantId}/files", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<StoredTenantFileViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Issues a token for a selected account and tenant with the requested scopes.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new token value and metadata returned by issuance.</returns>
        public async Task<CreatedApiTokenViewModel> CreateApiTokenAsync(
            CreateApiTokenRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync("ui-api/api-tokens", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<CreatedApiTokenViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Issues a scoped API token through the selected tenant's endpoint.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new tenant token value and metadata returned by issuance.</returns>
        public async Task<CreatedApiTokenViewModel> CreateTenantApiTokenAsync(
            Guid tenantId,
            CreateTenantApiTokenRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"ui-api/tenants/{tenantId}/api-tokens",
                request,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<CreatedApiTokenViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Submits changes to an existing token's permissions and lifecycle settings.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated token metadata returned by the server.</returns>
        public async Task<ApiTokenViewModel> UpdateApiTokenAsync(
            Guid tokenId,
            UpdateApiTokenRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"ui-api/api-tokens/{tokenId}", request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<ApiTokenViewModel>(cancellationToken: cancellationToken))!;
        }

        /// <summary>Requests removal of the selected API credential.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task DeleteApiTokenAsync(Guid tokenId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.DeleteAsync($"ui-api/api-tokens/{tokenId}", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Requests removal of a token under the selected tenant context.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task DeleteTenantApiTokenAsync(
            Guid tenantId,
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.DeleteAsync(
                $"ui-api/tenants/{tenantId}/api-tokens/{tokenId}",
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Lists the background tasks still active in the storage worker.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The requested active background task list.</returns>
        public async Task<IReadOnlyList<BackgroundTaskViewModel>> GetActiveBackgroundTasksAsync(
            CancellationToken cancellationToken = default)
        {
            return await GetBackgroundTasksAsync("ui-api/storage/tasks/active", cancellationToken);
        }

        /// <summary>Retrieves the completed storage task list with the requested limit.</summary>
        /// <param name="limit">Requested maximum number of completed task records.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The requested limited completed task list.</returns>
        public async Task<IReadOnlyList<BackgroundTaskViewModel>> GetCompletedBackgroundTasksAsync(
            int limit = 100,
            CancellationToken cancellationToken = default)
        {
            return await GetBackgroundTasksAsync(
                $"ui-api/storage/tasks/completed?limit={limit}",
                cancellationToken);
        }

        /// <summary>Retrieves details and result information for one background task.</summary>
        /// <param name="taskId">Identifier of the background task to inspect.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Task details or null when the task does not exist.</returns>
        public async Task<BackgroundTaskViewModel?> GetBackgroundTaskAsync(
            Guid taskId,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"ui-api/storage/tasks/{taskId}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<BackgroundTaskViewModel>(
                cancellationToken: cancellationToken);
        }

        /// <summary>Submits a storage consistency check to the background worker.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task QueueConsistencyCheckAsync(CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync("ui-api/storage/check-consistency", null, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Submits cleanup of deleted tenants to the background worker.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task QueueDeletedTenantCleanupAsync(CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PostAsync("ui-api/storage/cleanup-deleted-tenants", null, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Lists the persisted settings exposed for administration.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The settings exposed for administration.</returns>
        public async Task<IReadOnlyList<SystemSettingViewModel>> GetSystemSettingsAsync(
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync("ui-api/system-settings", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<SystemSettingViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Reads the revisioned transfer settings snapshot and its publication state.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Settings values, permitted bounds and current revision status.</returns>
        public async Task<FileTransferSettingsResponseModel> GetFileTransferSettingsAsync(CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.GetAsync("ui-api/settings/file-transfer", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            return await response.Content.ReadFromJsonAsync<FileTransferSettingsResponseModel>(cancellationToken)
                ?? throw new InvalidOperationException("The server returned an empty settings response.");
        }

        /// <summary>Submits an optimistic settings update and surfaces the latest snapshot when versions conflict.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Current server snapshot after saving or accepting the response for pending publication.</returns>
        /// <exception cref="FileTransferSettingsConflictException">The submitted expected revision differs from the server revision.</exception>
        public async Task<FileTransferSettingsResponseModel> UpdateFileTransferSettingsAsync(
            FileTransferSettingsUpdateRequestModel request, CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.PutAsJsonAsync("ui-api/settings/file-transfer", request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable)
            {
                var current = await response.Content.ReadFromJsonAsync<FileTransferSettingsResponseModel>(cancellationToken)
                    ?? throw new InvalidOperationException("The server returned an empty settings response.");
                if (response.StatusCode == HttpStatusCode.Conflict) throw new FileTransferSettingsConflictException(current);
                if (current.Status != "Pending")
                    throw new HttpRequestException("The settings service is unavailable; the save could not be confirmed.", null, response.StatusCode);
                // A 503 snapshot identifies a committed revision whose runtime publication is
                // pending. Returning it prevents accidental resubmission of an already saved edit.
                return current;
            }
            await EnsureSuccessAsync(response, cancellationToken);
            return await response.Content.ReadFromJsonAsync<FileTransferSettingsResponseModel>(cancellationToken)
                ?? throw new InvalidOperationException("The server returned an empty settings response.");
        }

        /// <summary>Looks up one persisted setting by name.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The named setting, or null if it does not exist.</returns>
        public async Task<SystemSettingViewModel?> GetSystemSettingAsync(
            string name,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync(
                $"ui-api/system-settings/{Uri.EscapeDataString(name)}",
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<SystemSettingViewModel>(
                cancellationToken: cancellationToken);
        }

        /// <summary>Submits a replacement value for a named setting exposed by the server.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The server representation of the updated setting.</returns>
        public async Task<SystemSettingViewModel> UpdateSystemSettingAsync(
            string name,
            UpdateSystemSettingRequestModel request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync(
                $"ui-api/system-settings/{Uri.EscapeDataString(name)}",
                request,
                cancellationToken);

            await EnsureSuccessAsync(response, cancellationToken);

            return (await response.Content.ReadFromJsonAsync<SystemSettingViewModel>(
                cancellationToken: cancellationToken))!;
        }

        /// <summary>Reads a task collection from the selected task-list endpoint.</summary>
        /// <param name="url">Relative route of the selected web API endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The storage task collection returned by the selected route.</returns>
        private async Task<IReadOnlyList<BackgroundTaskViewModel>> GetBackgroundTasksAsync(
            string url,
            CancellationToken cancellationToken)
        {
            var response = await _httpClient.GetAsync(url, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);

            return await response.Content.ReadFromJsonAsync<IReadOnlyList<BackgroundTaskViewModel>>(
                cancellationToken: cancellationToken)
                ?? [];
        }

        /// <summary>Submits a bodyless command under the selected user's administration route.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="action">Relative action segment under the selected user's management route.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private async Task PostUserActionAsync(Guid userId, string action, CancellationToken cancellationToken)
        {
            var response = await _httpClient.PostAsync($"ui-api/users/{userId}/{action}", null, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }

        /// <summary>Represents the response containing the newly generated recovery codes.</summary>
        private sealed class RecoveryCodesResponse
        {
            /// <summary>Gets or sets the replacement account recovery codes returned by the service.</summary>
            public string[] RecoveryCodes { get; set; } = [];
        }

        /// <summary>Converts an unsuccessful administration response into an error for the calling view.</summary>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private static async Task EnsureSuccessAsync(
            HttpResponseMessage response,
            CancellationToken cancellationToken)
        {
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Sign in is required.",
                HttpStatusCode.Forbidden => "The current user is not allowed to access this data.",
                HttpStatusCode.NotFound => "Requested item was not found.",
                _ => string.IsNullOrWhiteSpace(body)
                    ? $"Request failed with status {(int)response.StatusCode}."
                    : body
            };

            throw new InvalidOperationException(message);
        }
    }
}

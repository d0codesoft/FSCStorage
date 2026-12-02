using fsc_adm_cli.Infrastructure;
using Fsc.Client;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Services
{
    public sealed class FscAdminApiClient : IAsyncDisposable, IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly string? _login;
        private readonly string? _password;
        private readonly Func<CancellationToken, Task<string>>? _twoFactorCodeProvider;
        private readonly bool _useRecoveryCode;
        private readonly string _name_api_token = "X-Api-Key";
        private bool _hasAdminSession;

        public FscAdminApiClient(string serviceUrl, string apiToken, string? login = null, string? password = null,
            Func<CancellationToken, Task<string>>? twoFactorCodeProvider = null, bool useRecoveryCode = false)
            : this(serviceUrl, apiToken, login, password, twoFactorCodeProvider, useRecoveryCode, null)
        {
        }

        internal FscAdminApiClient(string serviceUrl, string apiToken, string? login, string? password,
            Func<CancellationToken, Task<string>>? twoFactorCodeProvider, bool useRecoveryCode, HttpMessageHandler? messageHandler)
        {
            var serviceUri = ClientTransportSecurity.GetServiceUri(serviceUrl);
            _login = login;
            _password = password;
            _twoFactorCodeProvider = twoFactorCodeProvider;
            _useRecoveryCode = useRecoveryCode;
            if (messageHandler is null)
            {
                var handler = ClientTransportSecurity.CreateHandler();
                handler.CookieContainer = new CookieContainer();
                handler.UseCookies = true;
                messageHandler = handler;
            }

            _httpClient = new HttpClient(messageHandler)
            {
                BaseAddress = serviceUri,
                Timeout = TimeSpan.FromMinutes(10)
            };

            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        public int MaxReadRetries { get; set; } = 3;

        public Task<IReadOnlyList<TenantDto>> GetTenantsAsync(CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<IReadOnlyList<TenantDto>>("ui-api/tenants", cancellationToken);
        }

        public Task<TenantDto> GetTenantByIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<TenantDto>($"ui-api/tenants/{tenantId}", cancellationToken);
        }

        public async Task<TenantDto?> GetMyTenantAsync(CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var response = await SendGetAsync("ui-api/tenant/me", null, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            return await ReadRequiredJsonAsync<TenantDto>(response, "Failed to get current tenant", cancellationToken).ConfigureAwait(false);
        }

        public async Task<TenantDto> CreateTenantAsync(string name, CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var request = CreateJsonRequest(HttpMethod.Post, "ui-api/tenants", new { name });
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<TenantDto>(response, "Failed to create tenant", cancellationToken).ConfigureAwait(false);
        }

        public Task<IReadOnlyList<ApiTokenDto>> GetTenantTokensAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<IReadOnlyList<ApiTokenDto>>($"ui-api/api-tokens?tenantId={tenantId}", cancellationToken);
        }

        public async Task<CreatedApiTokenResult> CreateApiTokenAsync(CreateApiTokenRequest request, CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var httpRequest = CreateJsonRequest(HttpMethod.Post, "ui-api/api-tokens", request);
            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);

            var result = await ReadRequiredJsonAsync<CreatedApiTokenResponse>(response, "Failed to create API token", cancellationToken).ConfigureAwait(false);
            return new CreatedApiTokenResult(
                new ApiTokenDto(
                    result.Id,
                    result.TenantId,
                    result.Name,
                    result.TokenPrefix,
                    true,
                    result.Scopes.Contains("files.read", StringComparer.OrdinalIgnoreCase),
                    result.Scopes.Contains("files.write", StringComparer.OrdinalIgnoreCase),
                    result.Scopes.Contains("files.delete", StringComparer.OrdinalIgnoreCase),
                    result.IsAdmin,
                    result.ExpiresUtc),
                result.Token);
        }

        public async Task RevokeApiTokenAsync(Guid tokenId, CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var request = CreateRequest(HttpMethod.Post, $"ui-api/api-tokens/{tokenId}/disable");
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw ApiException("Failed to revoke API token", response, body);
        }

        public async Task<SaveFileResultDto> UploadBytesAsync(
            string apiToken,
            string fileName,
            byte[] bytes,
            string? category,
            string? externalKey,
            CancellationToken cancellationToken = default)
        {
            await using var source = new MemoryStream(bytes, writable: false);
            return await UploadStreamAsync(apiToken, fileName, source, category, externalKey, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Streams an upload once; consumes and disposes source. A rejected ordinary POST is never replayed automatically.</summary>
        public async Task<SaveFileResultDto> UploadStreamAsync(
            string apiToken,
            string fileName,
            Stream source,
            string? category,
            string? externalKey,
            CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/files");
            request.Headers.Add(_name_api_token, apiToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var form = new MultipartFormDataContent();
            using var fileContent = new StreamContent(source);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(fileContent, "file", fileName);

            if (!string.IsNullOrWhiteSpace(category))
                form.Add(new StringContent(category), "category");

            if (!string.IsNullOrWhiteSpace(externalKey))
                form.Add(new StringContent(externalKey), "externalKey");

            request.Content = form;

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<SaveFileResultDto>(response, "Failed to upload file", cancellationToken).ConfigureAwait(false);
        }

        public Task<IReadOnlyList<StoredTenantFileDto>> GetFilesAsync(string apiToken, CancellationToken cancellationToken = default)
        {
            return GetJsonWithTokenAsync<IReadOnlyList<StoredTenantFileDto>>(apiToken, "api/files", cancellationToken);
        }

        public Task<StoredTenantFileDto?> TryGetFileInfoAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return GetOptionalJsonWithTokenAsync<StoredTenantFileDto>(apiToken, $"api/files/{fileGuid}/metadata", cancellationToken);
        }

        public Task<StoredTenantFileDto?> GetFileInfoAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return GetOptionalJsonWithTokenAsync<StoredTenantFileDto>(apiToken, $"api/files/{fileGuid}/metadata", cancellationToken);
        }

        // Compatibility helper for callers that explicitly require a byte array. Prefer DownloadFileToAsync for large files.
        public async Task<byte[]> DownloadFileAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            using var destination = new MemoryStream();
            await DownloadFileToAsync(apiToken, fileGuid, destination, cancellationToken).ConfigureAwait(false);
            return destination.ToArray();
        }

        public async Task DownloadFileToAsync(string apiToken, Guid fileGuid, Stream destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(destination);
            using var response = await SendGetAsync($"api/files/{fileGuid}", apiToken, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw ApiException("Failed to download file", response, body);
            }
            await response.Content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        public async Task DeleteFileAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/files/{fileGuid}");
            request.Headers.Add(_name_api_token, apiToken);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw ApiException("Failed to delete file", response, body);
        }

        public async Task<FileStorageBackgroundTaskDto> QueueFileStorageConsistencyCheckAsync(CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var request = CreateRequest(HttpMethod.Post, "ui-api/storage/check-consistency");
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<FileStorageBackgroundTaskDto>(
                response,
                "Failed to queue file storage consistency check",
                cancellationToken).ConfigureAwait(false);
        }

        private Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
        {
            return GetJsonWithCookieCoreAsync<T>(path, cancellationToken);
        }

        private Task<T> GetJsonWithTokenAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            return GetJsonWithTokenCoreAsync<T>(apiToken, path, cancellationToken);
        }

        private async Task<T?> GetOptionalJsonWithTokenAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            using var response = await SendGetAsync(path, apiToken, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return default;

            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        private async Task<T> GetJsonWithCookieCoreAsync<T>(string path, CancellationToken cancellationToken)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var response = await SendGetAsync(path, null, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        private async Task<T> GetJsonWithTokenCoreAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            using var response = await SendGetAsync(path, apiToken, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        private static async Task<T> ReadRequiredJsonAsync<T>(
            HttpResponseMessage response,
            string message,
            CancellationToken cancellationToken)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw ApiException(message, response, body);

            var result = JsonSerializer.Deserialize<T>(body, JsonOptions.Default);
            if (result is null)
                throw new InvalidOperationException($"{message}. Empty or invalid JSON response.");

            return result;
        }

        private Task<HttpResponseMessage> SendGetAsync(string path, string? apiToken, CancellationToken cancellationToken) =>
            TransferRetry.SendGetAsync(_httpClient, () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, path);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (apiToken is not null) request.Headers.Add(_name_api_token, apiToken);
                return request;
            }, MaxReadRetries, cancellationToken);

        private static Exception ApiException(string message, HttpResponseMessage response, string body) =>
            response.StatusCode == HttpStatusCode.TooManyRequests
                ? new TransferRejectedException(message, response, body)
                : CreateApiException(message, response.StatusCode, body);

        private static Exception CreateApiException(string message, HttpStatusCode statusCode, string body)
        {
            return new InvalidOperationException($"{message}. HTTP {(int)statusCode} {statusCode}. Response: {body}");
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string path, string apiToken)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add(_name_api_token, apiToken);
            return request;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return request;
        }

        private HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string path, T payload, string apiToken)
        {
            var request = CreateRequest(method, path, apiToken);
            request.Content = JsonContent.Create(payload, options: JsonOptions.Default);
            return request;
        }

        private HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string path, T payload)
        {
            var request = CreateRequest(method, path);
            request.Content = JsonContent.Create(payload, options: JsonOptions.Default);
            return request;
        }

        private async Task EnsureAdminSessionAsync(CancellationToken cancellationToken)
        {
            if (_hasAdminSession)
                return;

            if (string.IsNullOrWhiteSpace(_login) || string.IsNullOrWhiteSpace(_password))
                throw new InvalidOperationException("Admin login and password are required. Configure admin.conf or FSC_ADMIN_LOGIN and FSC_ADMIN_PASSWORD.");

            using var response = await _httpClient.PostAsJsonAsync(
                "auth/login",
                new { login = _login, password = _password },
                JsonOptions.Default,
                cancellationToken).ConfigureAwait(false);

            var session = await ReadAuthenticationResponseAsync(response, cancellationToken).ConfigureAwait(false);
            if (session.RequiresTwoFactor)
            {
                if (string.IsNullOrWhiteSpace(session.ChallengeToken) || _twoFactorCodeProvider is null)
                    throw new InvalidOperationException("Admin two-factor verification is required. Supply a verification code through the secure prompt or FSC_ADMIN_TWO_FACTOR_CODE.");

                var code = await _twoFactorCodeProvider(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(code))
                    throw new InvalidOperationException("Admin two-factor verification code is required.");
                using var verification = await _httpClient.PostAsJsonAsync(
                    _useRecoveryCode ? "auth/recovery-code" : "auth/two-factor",
                    new { challengeToken = session.ChallengeToken, code },
                    JsonOptions.Default,
                    cancellationToken).ConfigureAwait(false);
                session = await ReadAuthenticationResponseAsync(verification, cancellationToken).ConfigureAwait(false);
            }

            if (!session.IsAdmin || session.RequiresTwoFactor)
                throw new InvalidOperationException("An authenticated administrator account is required.");
            _hasAdminSession = true;
        }

        private static async Task<AuthSessionResponse> ReadAuthenticationResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Admin sign-in failed. HTTP {(int)response.StatusCode}. Check login credentials or the verification code.");

            try
            {
                return await response.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions.Default, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The service returned an empty authentication response.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The service returned an invalid authentication response.");
            }
        }

        private sealed record AuthSessionResponse(bool IsAdmin, bool RequiresTwoFactor, string? ChallengeToken);

        public void Dispose()
        {
            _httpClient.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            _httpClient.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    public sealed record TenantDto(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("tenantGuid")] Guid TenantGuid,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isActive")] bool IsActive);

    public sealed record ApiTokenDto(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("tokenPrefix")] string TokenPrefix,
        [property: JsonPropertyName("isActive")] bool IsActive,
        [property: JsonPropertyName("canRead")] bool CanRead,
        [property: JsonPropertyName("canWrite")] bool CanWrite,
        [property: JsonPropertyName("canDelete")] bool CanDelete,
        [property: JsonPropertyName("isAdmin")] bool IsAdmin,
        [property: JsonPropertyName("expiresUtc")] DateTimeOffset? ExpiresUtc);

    public sealed record CreateApiTokenRequest
    {
        [JsonPropertyName("tenantId")]
        public Guid TenantId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("canRead")]
        public bool CanRead { get; set; } = true;

        [JsonPropertyName("canWrite")]
        public bool CanWrite { get; set; }

        [JsonPropertyName("canDelete")]
        public bool CanDelete { get; set; }

        [JsonPropertyName("isAdmin")]
        public bool IsAdmin { get; set; }

        [JsonPropertyName("expiresUtc")]
        public DateTimeOffset? ExpiresUtc { get; set; }
    }

    public sealed record CreatedApiTokenResult(
        [property: JsonPropertyName("token")] ApiTokenDto Token,
        [property: JsonPropertyName("plainTextToken")] string PlainTextToken);

    public sealed record CreatedApiTokenResponse(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("tokenPrefix")] string TokenPrefix,
        [property: JsonPropertyName("token")] string Token,
        [property: JsonPropertyName("scopes")] string[] Scopes,
        [property: JsonPropertyName("isAdmin")] bool IsAdmin,
        [property: JsonPropertyName("expiresUtc")] DateTimeOffset? ExpiresUtc);

    public sealed record AuthMeResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isAdmin")] bool IsAdmin);

    public sealed record StoredTenantFileDto(
        [property: JsonPropertyName("tenantFileId")] Guid TenantFileId,
        [property: JsonPropertyName("fileGuid")] Guid FileGuid,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("storedFileId")] Guid StoredFileId,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("contentType")] string? ContentType,
        [property: JsonPropertyName("stateCompress")] FilestoreStateCompress FilestoreStateCompress,
        [property: JsonPropertyName("fileSize")] long FileSize,
        [property: JsonPropertyName("sha256")] string Sha256);

    public enum FilestoreStateCompress
    {
        NoCompressionNeeded = 0,
        CanBeCompressed = 1,
        Compressed = 2
    }

    public enum FileStorageBackgroundTaskType
    {
        MergeMultipartUpload = 0,
        CheckDatabaseConsistency = 1
    }

    public sealed record FileStorageBackgroundTaskDto(
        [property: JsonPropertyName("taskId")] Guid TaskId,
        [property: JsonPropertyName("type")] FileStorageBackgroundTaskType Type,
        [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc);

    public sealed record SaveFileResultDto(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonConverter(typeof(SaveFileStatusStringConverter))]
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("errorCode")] string? ErrorCode,
        [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
        [property: JsonPropertyName("file")] StoredTenantFileDto? File);
}

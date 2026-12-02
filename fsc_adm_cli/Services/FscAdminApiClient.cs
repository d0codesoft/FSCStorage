// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Infrastructure;
using Fsc.Client;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Services
{
    /// <summary>Provides administrative HTTPS commands and tenant-token file operations against FSCStorage.</summary>
    public sealed class FscAdminApiClient : IAsyncDisposable, IDisposable
    {
        /// <summary>Owned HTTP client that manages transport and response lifetimes.</summary>
        private readonly HttpClient _httpClient;
        /// <summary>Account name submitted when an administrative session is opened.</summary>
        private readonly string? _login;
        /// <summary>Administrative password held for the sign-in request.</summary>
        private readonly string? _password;
        /// <summary>Callback used to obtain a code when the server returns a verification challenge.</summary>
        private readonly Func<CancellationToken, Task<string>>? _twoFactorCodeProvider;
        /// <summary>Whether the verification request uses the recovery-code endpoint.</summary>
        private readonly bool _useRecoveryCode;
        /// <summary>Header name carrying the tenant credential on file requests.</summary>
        private readonly string _name_api_token = "X-Api-Key";
        /// <summary>Whether this instance completed administrative sign-in.</summary>
        private bool _hasAdminSession;
        /// <summary>Owner identity returned by the authenticated session, if present.</summary>
        private Guid? _authenticatedUserId;

        /// <summary>Initializes a new instance of the FscAdminApiClient class.</summary>
        /// <param name="serviceUrl">Absolute HTTPS base address of the FSCStorage service.</param>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="login">Account login identifier supplied to the sign-in endpoint.</param>
        /// <param name="password">Account password submitted for authentication.</param>
        /// <param name="twoFactorCodeProvider">Optional callback that supplies a verification code when challenged.</param>
        /// <param name="useRecoveryCode">True to use the recovery-code endpoint for challenge completion.</param>
        public FscAdminApiClient(string serviceUrl, string apiToken, string? login = null, string? password = null,
            Func<CancellationToken, Task<string>>? twoFactorCodeProvider = null, bool useRecoveryCode = false)
            : this(serviceUrl, apiToken, login, password, twoFactorCodeProvider, useRecoveryCode, null)
        {
        }

        /// <summary>Initializes a new instance of the FscAdminApiClient class.</summary>
        /// <param name="serviceUrl">Absolute HTTPS base address of the FSCStorage service.</param>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="login">Account login identifier supplied to the sign-in endpoint.</param>
        /// <param name="password">Account password submitted for authentication.</param>
        /// <param name="twoFactorCodeProvider">Optional callback that supplies a verification code when challenged.</param>
        /// <param name="useRecoveryCode">True to use the recovery-code endpoint for challenge completion.</param>
        /// <param name="messageHandler">Optional HTTP message handler owned by the resulting client.</param>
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

        /// <summary>Gets or sets the allowed number of retries for HTTP 429 read responses.</summary>
        public int MaxReadRetries { get; set; } = 3;

        /// <summary>Lists tenants accessible to the signed-in administrator.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenants visible to the authenticated account.</returns>
        public Task<IReadOnlyList<TenantDto>> GetTenantsAsync(CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<IReadOnlyList<TenantDto>>("ui-api/tenants", cancellationToken);
        }

        /// <summary>Retrieves one tenant by its internal identifier.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The requested tenant's metadata.</returns>
        public Task<TenantDto> GetTenantByIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<TenantDto>($"ui-api/tenants/{tenantId}", cancellationToken);
        }

        /// <summary>Requests the default tenant exposed by the current web session.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The current session's default tenant, or null when absent.</returns>
        public async Task<TenantDto?> GetMyTenantAsync(CancellationToken cancellationToken = default)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var response = await SendGetAsync("ui-api/tenant/me", null, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            return await ReadRequiredJsonAsync<TenantDto>(response, "Failed to get current tenant", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Creates a tenant owned by the signed-in administrator.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created tenant's metadata.</returns>
        public Task<TenantDto> CreateTenantAsync(string name, CancellationToken cancellationToken = default) =>
            CreateTenantCoreAsync(name, null, cancellationToken);

        /// <summary>Creates a tenant owned by the specified user.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created tenant's metadata.</returns>
        /// <exception cref="ArgumentException">The specified owner ID is empty.</exception>
        public Task<TenantDto> CreateTenantForUserAsync(string name, Guid userId, CancellationToken cancellationToken = default)
        {
            if (userId == Guid.Empty)
                throw new ArgumentException("A non-empty user ID is required.", nameof(userId));
            return CreateTenantCoreAsync(name, userId, cancellationToken);
        }

        /// <summary>Signs in and submits the selected owner with the tenant name.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Metadata returned for the new tenant.</returns>
        private async Task<TenantDto> CreateTenantCoreAsync(string name, Guid? userId, CancellationToken cancellationToken)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            var owner = userId ?? _authenticatedUserId;
            if (owner is null || owner == Guid.Empty)
                throw new InvalidOperationException("The service session has no user ID. Specify the tenant owner with --user-id.");
            using var request = CreateJsonRequest(HttpMethod.Post, "ui-api/tenants", new { name, userId = owner.Value });
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<TenantDto>(response, "Failed to create tenant", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Lists the selected tenant's token metadata without asking for token secrets.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenant's token metadata, which can be empty.</returns>
        public Task<IReadOnlyList<ApiTokenDto>> GetTenantTokensAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return GetJsonAsync<IReadOnlyList<ApiTokenDto>>($"ui-api/api-tokens?tenantId={tenantId}", cancellationToken);
        }

        /// <summary>Issues a scoped API token and maps the returned scopes into the CLI model.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The issued token and the metadata returned by the service.</returns>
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

        /// <summary>Disables an API token so future requests cannot authenticate with it.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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

        /// <summary>Uploads a caller-provided byte array using the single-request file endpoint.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <param name="bytes">File bytes to upload or byte count to format, according to the operation.</param>
        /// <param name="category">Optional categorization value sent as multipart form metadata.</param>
        /// <param name="externalKey">Optional tenant-specific key used by the server to identify a logical file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The server's save outcome and file metadata when available.</returns>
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
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <param name="source">Readable file content stream owned by the upload call.</param>
        /// <param name="category">Optional categorization value sent as multipart form metadata.</param>
        /// <param name="externalKey">Optional tenant-specific key used by the server to identify a logical file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The server's save outcome and file metadata when available.</returns>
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

        /// <summary>Lists files accessible through the supplied tenant credential.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Files visible to the supplied tenant credential.</returns>
        public Task<IReadOnlyList<StoredTenantFileDto>> GetFilesAsync(string apiToken, CancellationToken cancellationToken = default)
        {
            return GetJsonWithTokenAsync<IReadOnlyList<StoredTenantFileDto>>(apiToken, "api/files", cancellationToken);
        }

        /// <summary>Looks up metadata and treats an HTTP 404 response as an absent file.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>File metadata or null when the server returns HTTP 404.</returns>
        public Task<StoredTenantFileDto?> TryGetFileInfoAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return GetOptionalJsonWithTokenAsync<StoredTenantFileDto>(apiToken, $"api/files/{fileGuid}/metadata", cancellationToken);
        }

        /// <summary>Retrieves file metadata, including the storage state and logical size.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>File metadata or null when the server returns HTTP 404.</returns>
        public Task<StoredTenantFileDto?> GetFileInfoAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return GetOptionalJsonWithTokenAsync<StoredTenantFileDto>(apiToken, $"api/files/{fileGuid}/metadata", cancellationToken);
        }

        // Compatibility helper for callers that explicitly require a byte array. Prefer DownloadFileToAsync for large files.
        /// <summary>Downloads file content into an in-memory byte array for small diagnostic payloads.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Downloaded payload bytes.</returns>
        public async Task<byte[]> DownloadFileAsync(string apiToken, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            using var destination = new MemoryStream();
            await DownloadFileToAsync(apiToken, fileGuid, destination, cancellationToken).ConfigureAwait(false);
            return destination.ToArray();
        }

        /// <summary>Copies the HTTP response body into a caller-owned destination stream.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="destination">Caller-owned writable stream receiving the downloaded bytes.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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

        /// <summary>Deletes the selected file through the tenant API.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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

        /// <summary>Queues a consistency check through the web administration endpoint.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Metadata for the accepted background task.</returns>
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

        /// <summary>Dispatches a JSON read under the administrative cookie session.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The typed service response.</returns>
        private Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
        {
            return GetJsonWithCookieCoreAsync<T>(path, cancellationToken);
        }

        /// <summary>Dispatches a JSON read with the supplied tenant API token.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The typed service response.</returns>
        private Task<T> GetJsonWithTokenAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            return GetJsonWithTokenCoreAsync<T>(apiToken, path, cancellationToken);
        }

        /// <summary>Reads a typed JSON response and maps a missing resource to the default value.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The typed response, or the default value for a missing resource.</returns>
        private async Task<T?> GetOptionalJsonWithTokenAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            using var response = await SendGetAsync(path, apiToken, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return default;

            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Ensures a signed-in administrator before reading a JSON endpoint.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The typed administrative response.</returns>
        private async Task<T> GetJsonWithCookieCoreAsync<T>(string path, CancellationToken cancellationToken)
        {
            await EnsureAdminSessionAsync(cancellationToken).ConfigureAwait(false);

            using var response = await SendGetAsync(path, null, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reads a required response without requiring a web login.</summary>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The typed tenant response.</returns>
        private async Task<T> GetJsonWithTokenCoreAsync<T>(string apiToken, string path, CancellationToken cancellationToken)
        {
            using var response = await SendGetAsync(path, apiToken, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<T>(response, $"Failed to GET {path}", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Rejects failed HTTP responses and deserializes a required JSON result.</summary>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>The deserialized response payload.</returns>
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

        /// <summary>Sends a reconstructible GET request with bounded read retries.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The final response, owned by the caller.</returns>
        private Task<HttpResponseMessage> SendGetAsync(string path, string? apiToken, CancellationToken cancellationToken) =>
            TransferRetry.SendGetAsync(_httpClient, () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, path);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (apiToken is not null) request.Headers.Add(_name_api_token, apiToken);
                return request;
            }, MaxReadRetries, cancellationToken);

        /// <summary>Maps HTTP 429 to a typed rejection and builds an error for other failures.</summary>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        /// <param name="body">HTTP error response body to parse for the machine-readable code.</param>
        /// <returns>Exception describing the service rejection.</returns>
        private static Exception ApiException(string message, HttpResponseMessage response, string body) =>
            response.StatusCode == HttpStatusCode.TooManyRequests
                ? new TransferRejectedException(message, response, body)
                : CreateApiException(message, response.StatusCode, body);

        /// <summary>Builds an operation error with the response status and body.</summary>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="statusCode">HTTP response status used to classify the failure.</param>
        /// <param name="body">HTTP error response body to parse for the machine-readable code.</param>
        /// <returns>Exception describing the unsuccessful response.</returns>
        private static Exception CreateApiException(string message, HttpStatusCode statusCode, string body)
        {
            return new InvalidOperationException($"{message}. HTTP {(int)statusCode} {statusCode}. Response: {body}");
        }

        /// <summary>Constructs a relative HTTP request that accepts JSON responses.</summary>
        /// <param name="method">HTTP method of the new request.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <returns>New HTTP request owned by the caller.</returns>
        private HttpRequestMessage CreateRequest(HttpMethod method, string path, string apiToken)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add(_name_api_token, apiToken);
            return request;
        }

        /// <summary>Constructs a relative HTTP request that accepts JSON responses.</summary>
        /// <param name="method">HTTP method of the new request.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <returns>New HTTP request owned by the caller.</returns>
        private HttpRequestMessage CreateRequest(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return request;
        }

        /// <summary>Creates a request carrying a serialized JSON body.</summary>
        /// <param name="method">HTTP method of the new request.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="payload">Value serialized as the outgoing JSON body.</param>
        /// <param name="apiToken">Tenant API credential sent in an HTTPS request header.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>New HTTP request with JSON content owned by the caller.</returns>
        private HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string path, T payload, string apiToken)
        {
            var request = CreateRequest(method, path, apiToken);
            request.Content = JsonContent.Create(payload, options: JsonOptions.Default);
            return request;
        }

        /// <summary>Creates a request carrying a serialized JSON body.</summary>
        /// <param name="method">HTTP method of the new request.</param>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="payload">Value serialized as the outgoing JSON body.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>New HTTP request with JSON content owned by the caller.</returns>
        private HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string path, T payload)
        {
            var request = CreateRequest(method, path);
            request.Content = JsonContent.Create(payload, options: JsonOptions.Default);
            return request;
        }

        /// <summary>Signs in and completes an optional verification challenge before administrative actions.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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
            _authenticatedUserId = session.Identifier;
            _hasAdminSession = true;
        }

        /// <summary>Validates and parses a sign-in or verification response without including its raw body in errors.</summary>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Session information or the pending verification challenge.</returns>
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

        /// <summary>Models the administrator sign-in result and any required verification challenge.</summary>
        /// <param name="IsAdmin">Whether the response or requested token carries administrative privileges.</param>
        /// <param name="RequiresTwoFactor">Whether sign-in is waiting for a verification challenge to be completed.</param>
        /// <param name="ChallengeToken">Temporary challenge identifier returned by the sign-in step, if required.</param>
        /// <param name="Identifier">Authenticated account identifier declared by the sign-in response.</param>
        private sealed record AuthSessionResponse(bool IsAdmin, bool RequiresTwoFactor, string? ChallengeToken, Guid? Identifier);

        /// <summary>Disposes the HTTP client owned by the administrative API client.</summary>
        public void Dispose()
        {
            _httpClient.Dispose();
        }

        /// <summary>Releases the owned HTTP client and completes synchronously.</summary>
        public ValueTask DisposeAsync()
        {
            _httpClient.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Identifies a tenant and its current availability in an administrative response.</summary>
    /// <param name="Id">Stable identifier of the returned record.</param>
    /// <param name="TenantGuid">External tenant identifier used by clients and authentication headers.</param>
    /// <param name="Name">Display name associated with the tenant, account or token record.</param>
    /// <param name="IsActive">Whether the returned record is currently active.</param>
    public sealed record TenantDto(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("tenantGuid")] Guid TenantGuid,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isActive")] bool IsActive);

    /// <summary>Describes tenant-token identity and permission flags without storing the plaintext credential.</summary>
    /// <param name="Id">Stable identifier of the returned record.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="Name">Display name associated with the tenant, account or token record.</param>
    /// <param name="TokenPrefix">Non-secret prefix used to recognize a token without exposing its credential.</param>
    /// <param name="IsActive">Whether the returned record is currently active.</param>
    /// <param name="CanRead">Whether the token grants permission to read files.</param>
    /// <param name="CanWrite">Whether the token grants permission to upload files.</param>
    /// <param name="CanDelete">Whether the token grants permission to delete files.</param>
    /// <param name="IsAdmin">Whether the response or requested token carries administrative privileges.</param>
    /// <param name="ExpiresUtc">Optional UTC expiration after which the token cannot authenticate.</param>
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

    /// <summary>Supplies the owner, scopes and expiration requested when issuing a tenant token.</summary>
    public sealed record CreateApiTokenRequest
    {
        /// <summary>Gets the internal tenant identifier used for administration.</summary>
        [JsonPropertyName("tenantId")]
        public Guid TenantId { get; set; }

        /// <summary>Gets the display name submitted or returned for the represented entity.</summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>Gets whether the token grants permission to read files.</summary>
        [JsonPropertyName("canRead")]
        public bool CanRead { get; set; } = true;

        /// <summary>Gets whether the token grants permission to upload files.</summary>
        [JsonPropertyName("canWrite")]
        public bool CanWrite { get; set; }

        /// <summary>Gets whether the token grants permission to delete files.</summary>
        [JsonPropertyName("canDelete")]
        public bool CanDelete { get; set; }

        /// <summary>Gets whether the represented account, token or session has administrator privileges.</summary>
        [JsonPropertyName("isAdmin")]
        public bool IsAdmin { get; set; }

        /// <summary>Gets the optional UTC time at which the token expires.</summary>
        [JsonPropertyName("expiresUtc")]
        public DateTimeOffset? ExpiresUtc { get; set; }
    }

    /// <summary>Pairs the newly returned plaintext credential with its administrative metadata.</summary>
    /// <param name="Token">Plaintext credential returned when a token is created.</param>
    /// <param name="PlainTextToken">Plaintext token returned by the issuance request, intended for secure storage.</param>
    public sealed record CreatedApiTokenResult(
        [property: JsonPropertyName("token")] ApiTokenDto Token,
        [property: JsonPropertyName("plainTextToken")] string PlainTextToken);

    /// <summary>Represents the server's one-time token response before scope mapping.</summary>
    /// <param name="Id">Stable identifier of the returned record.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="Name">Display name associated with the tenant, account or token record.</param>
    /// <param name="TokenPrefix">Non-secret prefix used to recognize a token without exposing its credential.</param>
    /// <param name="Token">Plaintext credential returned when a token is created.</param>
    /// <param name="Scopes">Permission scope names reported for the token or account.</param>
    /// <param name="IsAdmin">Whether the response or requested token carries administrative privileges.</param>
    /// <param name="ExpiresUtc">Optional UTC expiration after which the token cannot authenticate.</param>
    public sealed record CreatedApiTokenResponse(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("tokenPrefix")] string TokenPrefix,
        [property: JsonPropertyName("token")] string Token,
        [property: JsonPropertyName("scopes")] string[] Scopes,
        [property: JsonPropertyName("isAdmin")] bool IsAdmin,
        [property: JsonPropertyName("expiresUtc")] DateTimeOffset? ExpiresUtc);

    /// <summary>Represents the current account returned by the server authentication API.</summary>
    /// <param name="Name">Display name associated with the tenant, account or token record.</param>
    /// <param name="IsAdmin">Whether the response or requested token carries administrative privileges.</param>
    public sealed record AuthMeResponse(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("isAdmin")] bool IsAdmin);

    /// <summary>Describes a stored tenant file and the metadata used by the file diagnostic.</summary>
    /// <param name="TenantFileId">The internal identifier of the logical file record.</param>
    /// <param name="FileGuid">Public file identifier used for reads and deletes after publication.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="StoredFileId">Identifier of the physical content record after publication, if available.</param>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="FilestoreStateCompress">The compression state recorded for the stored content.</param>
    /// <param name="FileSize">File content length in bytes.</param>
    /// <param name="Sha256">The SHA-256 digest associated with the stored content.</param>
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

    /// <summary>Represents the server's compression metadata for a stored file.</summary>
    public enum FilestoreStateCompress
    {
        /// <summary>The storage record marks the content as not requiring compression.</summary>
        NoCompressionNeeded = 0,
        /// <summary>The storage record marks the content as eligible for compression.</summary>
        CanBeCompressed = 1,
        /// <summary>The storage record marks the content as compressed.</summary>
        Compressed = 2
    }

    /// <summary>Identifies the kind of durable storage operation reported by the server.</summary>
    public enum FileStorageBackgroundTaskType
    {
        /// <summary>Assembles and commits a multipart session.</summary>
        MergeMultipartUpload = 0,
        /// <summary>Checks registered metadata and physical storage consistency.</summary>
        CheckDatabaseConsistency = 1
    }

    /// <summary>Describes an accepted background task returned by the storage administration endpoint.</summary>
    /// <param name="TaskId">The durable identifier assigned to the background task.</param>
    /// <param name="Type">Storage operation scheduled by the background queue.</param>
    /// <param name="CreatedAtUtc">UTC time when the server created the record.</param>
    public sealed record FileStorageBackgroundTaskDto(
        [property: JsonPropertyName("taskId")] Guid TaskId,
        [property: JsonPropertyName("type")] FileStorageBackgroundTaskType Type,
        [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc);

    /// <summary>Reports the administrative upload outcome and associated file metadata.</summary>
    /// <param name="Success">Whether the server reports the operation succeeded.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="ErrorCode">The machine-readable server error code, when present.</param>
    /// <param name="ErrorMessage">Server-supplied explanation of the operation failure, if present.</param>
    /// <param name="File">Returned logical file metadata when the save operation supplies it.</param>
    public sealed record SaveFileResultDto(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonConverter(typeof(SaveFileStatusStringConverter))]
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("errorCode")] string? ErrorCode,
        [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
        [property: JsonPropertyName("file")] StoredTenantFileDto? File);
}

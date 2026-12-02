// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using Fsc.Client;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace scp_fs_cli.Services
{
    /// <summary>Wraps file and multipart endpoints authenticated by a tenant API credential.</summary>
    public sealed class FscFileStorageClient : IDisposable
    {
        /// <summary>Owned HTTP client that manages transport and response lifetimes.</summary>
        private readonly HttpClient _httpClient;

        /// <summary>Names authentication headers carried by storage API requests.</summary>
        private static class ApiKeyAuthenticationOptions
        {
            /// <summary>Gets hTTP header name for the plaintext API credential.</summary>
            public static string ApiKey { get; } = "X-Api-Key";
            /// <summary>Gets hTTP header name for the token identifier.</summary>
            public static string TokenId { get; } = "Token-Id";
        }

        /// <summary>Initializes a new instance of the FscFileStorageClient class.</summary>
        /// <param name="config">Endpoint, API credential and tenant identity used to configure the client.</param>
        public FscFileStorageClient(ClientConfig config) : this(config, null) { }

        /// <summary>Initializes a new instance of the FscFileStorageClient class.</summary>
        /// <param name="config">Endpoint, API credential and tenant identity used to configure the client.</param>
        /// <param name="messageHandler">Optional HTTP message handler owned by the resulting client.</param>
        public FscFileStorageClient(ClientConfig config, HttpMessageHandler? messageHandler)
        {
            var serviceUri = ClientTransportSecurity.GetServiceUri(config.ServiceUrl);
            Config = config;
            var handler = messageHandler ?? CreateHandler(config.ServerCertificateSha256);

            _httpClient = new HttpClient(handler)
            {
                BaseAddress = serviceUri,
                Timeout = Timeout.InfiniteTimeSpan
            };

            _httpClient.DefaultRequestHeaders.Add(ApiKeyAuthenticationOptions.ApiKey, config.ApiToken);
            if (config.TenantGuid is Guid tenantGuid && tenantGuid != Guid.Empty)
                _httpClient.DefaultRequestHeaders.Add("X-Tenant-Id", tenantGuid.ToString());
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        /// <summary>Creates a TLS handler that can trust a pinned server certificate without an installed issuing CA.</summary>
        /// <param name="certificateSha256">Expected SHA-256 certificate fingerprint in hexadecimal, optionally separated by colons.</param>
        /// <returns>HTTPS handler with normal platform validation or the configured certificate pin.</returns>
        /// <exception cref="ArgumentException">The configured fingerprint is not a 32-byte hexadecimal value.</exception>
        private static HttpClientHandler CreateHandler(string? certificateSha256)
        {
            if (certificateSha256 is null)
                return ClientTransportSecurity.CreateHandler();

            var fingerprint = certificateSha256.Trim().Replace(":", string.Empty, StringComparison.Ordinal);
            if (fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
                throw new ArgumentException("client.config: serverCertificateSha256 must contain 64 hexadecimal digits.");

            const X509ChainStatusFlags allowedChainErrors = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;
            var handler = ClientTransportSecurity.CreateHandler();
            handler.ServerCertificateCustomValidationCallback = (_, certificate, chain, errors) =>
                certificate is not null
                && string.Equals(fingerprint, certificate.GetCertHashString(HashAlgorithmName.SHA256), StringComparison.OrdinalIgnoreCase)
                && (errors == SslPolicyErrors.None
                    || (errors == SslPolicyErrors.RemoteCertificateChainErrors
                        && chain?.ChainStatus is { Length: > 0 } status
                        && status.All(entry => (entry.Status & ~allowedChainErrors) == 0)));
            return handler;
        }

        /// <summary>Gets or sets the allowed number of retries for HTTP 429 read responses.</summary>
        public int MaxReadRetries { get; set; } = 3;

        /// <summary>Gets the configured endpoint and tenant credential used by this instance.</summary>
        public ClientConfig Config { get; }
        /// <summary>Gets the normalized service base address used for relative paths.</summary>
        public string ServiceUrl => Config.ServiceUrl;

        /// <summary>Queries the current server upload and part-size limits used to plan a file transfer.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Current server size limits and maximum part count.</returns>
        public async Task<MultipartUploadCapabilities> GetMultipartCapabilitiesAsync(CancellationToken cancellationToken = default)
        {
            using var response = await TransferRetry.SendGetAsync(_httpClient,
                () => new HttpRequestMessage(HttpMethod.Get, "api/multipart/capabilities"), MaxReadRetries, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<MultipartUploadCapabilities>(response, "Multipart capabilities failed", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Retrieves the status of a multipart session through the bounded GET retry path.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Latest server snapshot for the requested session.</returns>
        public async Task<MultipartUploadStatusResult> GetMultipartStatusAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            using var response = await TransferRetry.SendGetAsync(_httpClient, () => new HttpRequestMessage(HttpMethod.Get, $"api/multipart/{uploadId}/status"), MaxReadRetries, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<MultipartUploadStatusResult>(
                response,
                "Multipart status failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Streams a local file as one multipart form request without automatic replay.</summary>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="category">Optional categorization value sent as multipart form metadata.</param>
        /// <param name="externalKey">Optional tenant-specific key used by the server to identify a logical file.</param>
        /// <param name="onBytesRead">Callback receiving the number of payload bytes read from the local stream.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Business outcome of the standard save request.</returns>
        public async Task<SaveFileResult> UploadWholeFileAsync(
            FileInfo fileInfo,
            string? category,
            string? externalKey,
            Action<long> onBytesRead,
            CancellationToken cancellationToken = default)
        {
            await using var stream = new ProgressReadStream(fileInfo.OpenRead(), onBytesRead);
            using var content = new MultipartFormDataContent();
            using var fileContent = new StreamContent(stream);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(ContentTypes.Get(fileInfo.Extension));

            content.Add(fileContent, "file", fileInfo.Name);

            if (!string.IsNullOrWhiteSpace(category))
                content.Add(new StringContent(category), "category");

            if (!string.IsNullOrWhiteSpace(externalKey))
                content.Add(new StringContent(externalKey), "externalKey");

            using var response = await _httpClient.PostAsync("api/files", content, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<SaveFileResult>(
                response,
                "Simple upload failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Opens a resumable session with the declared file size, part size and checksum.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new session identifier, effective part layout and creation metadata.</returns>
        public async Task<InitMultipartUploadResult> InitMultipartAsync(
            InitMultipartUploadRequest request,
            CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.PostAsJsonAsync(
                "api/multipart/init",
                request,
                JsonOptions.Default,
                cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<InitMultipartUploadResult>(
                response,
                "Multipart init failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Opens the selected file slice and streams it to its existing multipart session.</summary>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="partNumber">One-based index of the part within its multipart session.</param>
        /// <param name="partSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
        /// <param name="onBytesRead">Callback receiving the number of payload bytes read from the local stream.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Metadata for the uploaded session part.</returns>
        public async Task<UploadMultipartPartResult> UploadPartAsync(
            FileInfo fileInfo,
            Guid uploadId,
            int partNumber,
            long partSize,
            Action<long> onBytesRead,
            CancellationToken cancellationToken = default)
        {
            // Derive the same byte range on each permitted retry of this numbered part.
            var offset = (partNumber - 1L) * partSize;
            var length = Math.Min(partSize, fileInfo.Length - offset);
            if (length <= 0)
                throw new InvalidOperationException($"Invalid part length for part {partNumber}.");

            await using var fileStream = new FileStream(
                fileInfo.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1024 * 128,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            fileStream.Position = offset;

            await using var limitedStream = new LimitedReadStream(fileStream, length);
            await using var trackedStream = new ProgressReadStream(limitedStream, onBytesRead);
            using var content = new MultipartFormDataContent();
            using var streamContent = new StreamContent(trackedStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(streamContent, "file", fileInfo.Name);

            using var response = await _httpClient.PutAsync(
                $"api/multipart/{uploadId}/parts/{partNumber}",
                content,
                cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<UploadMultipartPartResult>(
                response,
                $"Multipart part {partNumber} failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Requests termination of a multipart session before publication.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The server's outcome of the abort request.</returns>
        public async Task<AbortMultipartUploadResult> AbortMultipartAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.PostAsync($"api/multipart/{uploadId}/abort", content: null, cancellationToken).ConfigureAwait(false);
            return await ReadRequiredJsonAsync<AbortMultipartUploadResult>(
                response,
                "Multipart abort failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Submits a completion request for the server to assemble the uploaded parts.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The scheduling or committed state reported by the server.</returns>
        public async Task<CompleteMultipartUploadResult> CompleteMultipartAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.PostAsync(
                $"api/multipart/{uploadId}/complete",
                content: null,
                cancellationToken).ConfigureAwait(false);

            return await ReadRequiredJsonAsync<CompleteMultipartUploadResult>(
                response,
                "Multipart complete failed",
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Streams a file response into the supplied destination while holding the response open.</summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="destination">Caller-owned writable stream receiving the downloaded bytes.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task DownloadFileToAsync(Guid fileGuid, Stream destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(destination);
            using var response = await TransferRetry.SendGetAsync(_httpClient,
                () => new HttpRequestMessage(HttpMethod.Get, $"api/files/{fileGuid}"), MaxReadRetries, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw response.StatusCode == HttpStatusCode.TooManyRequests
                    ? new TransferRejectedException("Download failed", response, body)
                    : CreateApiException("Download failed", response.StatusCode, body);
            }
            await response.Content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Releases the HTTP client and its message handler.</summary>
        public void Dispose()
        {
            _httpClient.Dispose();
        }

        /// <summary>Creates a typed throttling exception for HTTP 429 or an operation error otherwise.</summary>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="statusCode">HTTP response status used to classify the failure.</param>
        /// <param name="responseText">Text of the unsuccessful HTTP response, if available.</param>
        /// <returns>Exception corresponding to the supplied HTTP failure.</returns>
        public static Exception CreateApiException(string message, HttpStatusCode statusCode, string responseText)
        {
            var body = string.IsNullOrWhiteSpace(responseText) ? "<empty>" : responseText;
            if (statusCode == HttpStatusCode.TooManyRequests)
            {
                using var response = new HttpResponseMessage(statusCode);
                return new TransferRejectedException(message, response, body);
            }
            return new InvalidOperationException($"{message}. HTTP {(int)statusCode} {statusCode}. Response: {body}");
        }

        /// <summary>Reads a successful response as the requested wire model or reports an HTTP failure.</summary>
        /// <param name="response">HTTP response whose status, headers or content the operation reads.</param>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>Deserialized service response.</returns>
        private static async Task<T> ReadRequiredJsonAsync<T>(
            HttpResponseMessage response,
            string message,
            CancellationToken cancellationToken)
        {
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw response.StatusCode == HttpStatusCode.TooManyRequests
                    ? new TransferRejectedException(message, response, responseText)
                    : CreateApiException(message, response.StatusCode, responseText);

            return JsonSerializer.Deserialize<T>(responseText, JsonOptions.Default)
                ?? throw new InvalidOperationException($"{message}. Server returned invalid response.");
        }

    }
}

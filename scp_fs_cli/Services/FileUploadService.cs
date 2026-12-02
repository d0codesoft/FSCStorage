// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using Fsc.Client;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace scp_fs_cli.Services
{
    /// <summary>Selects the upload flow from server capabilities and coordinates progress, part retries and completion polling.</summary>
    public sealed class FileUploadService
    {
        /// <summary>Delay between multipart status requests while waiting for server-side assembly.</summary>
        private static readonly TimeSpan MultipartCompletionPollDelay = TimeSpan.FromSeconds(2);

        /// <summary>Factory used to obtain the configured client for each upload.</summary>
        private readonly ClientCliClientFactory _clientFactory;

        /// <summary>Initializes a new instance of the FileUploadService class.</summary>
        /// <param name="clientFactory">Factory that loads configuration and creates the file API client for an upload.</param>
        public FileUploadService(ClientCliClientFactory clientFactory)
        {
            _clientFactory = clientFactory;
        }

        /// <summary>Validates the file and negotiates a single-request or multipart transfer with the server.</summary>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="threads">Requested number of parallel part transfers.</param>
        /// <param name="retries">Maximum number of safe retries allowed for each part request.</param>
        /// <param name="configPath">Configuration file path, or null to use the executable's default path.</param>
        /// <param name="category">Optional categorization value sent as multipart form metadata.</param>
        /// <param name="externalKey">Optional tenant-specific key used by the server to identify a logical file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task UploadAsync(
            FileInfo fileInfo,
            int threads,
            int retries,
            string? configPath,
            string? category,
            string? externalKey,
            CancellationToken cancellationToken = default)
        {
            if (!fileInfo.Exists)
                throw new FileNotFoundException($"File not found: {fileInfo.FullName}");

            if (threads <= 0)
                throw new ArgumentOutOfRangeException(nameof(threads), "Thread count must be greater than 0.");

            if (retries < 0 || retries > TransferRetry.MaximumRetries)
                throw new ArgumentOutOfRangeException(nameof(retries), $"Retry count must be between 0 and {TransferRetry.MaximumRetries}.");

            using var client = await _clientFactory.CreateAsync(configPath, cancellationToken).ConfigureAwait(false);

            Console.WriteLine($"Service: {client.ServiceUrl}");
            Console.WriteLine($"File: {fileInfo.FullName}");
            Console.WriteLine($"Size: {SizeFormatter.Format(fileInfo.Length)} : {fileInfo.Length} bytes");

            var capabilities = await client.GetMultipartCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            if (capabilities.MaxSingleFileBytes <= 0)
                throw new InvalidDataException("The service returned an invalid standard-upload size limit.");
            UploadResult result;
            if (fileInfo.Length <= capabilities.MaxSingleFileBytes)
            {
                Console.WriteLine("Mode: simple upload");
                result = await UploadWholeFileAsync(client, fileInfo, category, externalKey, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(category) || !string.IsNullOrWhiteSpace(externalKey))
                    throw new ArgumentException("Multipart uploads do not support --category or --external-key. Remove these options or upload a file within the standard-upload limit.");

                var effectiveThreads = threads;
                var partSize = CalculateOptimalPartSize(fileInfo.Length, effectiveThreads, capabilities);

                Console.WriteLine("Mode: multipart upload");
                Console.WriteLine($"Threads: {effectiveThreads}");
                Console.WriteLine($"Part size: {SizeFormatter.Format(partSize)}");

                result = await UploadMultipartAsync(
                    client,
                    fileInfo,
                    effectiveThreads,
                    partSize,
                    retries,
                    cancellationToken).ConfigureAwait(false);
            }

            Console.WriteLine("Upload finished.");
            Console.WriteLine(result.ToDisplayString());
        }

        /// <summary>Sends a standard upload and rejects an unsuccessful result before reporting completion.</summary>
        /// <param name="client">Storage HTTP client used for this operation.</param>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="category">Optional categorization value sent as multipart form metadata.</param>
        /// <param name="externalKey">Optional tenant-specific key used by the server to identify a logical file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The completed standard upload outcome for console display.</returns>
        private static async Task<UploadResult> UploadWholeFileAsync(
            FscFileStorageClient client,
            FileInfo fileInfo,
            string? category,
            string? externalKey,
            CancellationToken cancellationToken)
        {
            using var progress = new ProgressReporter("Uploading", fileInfo.Length);
            var saveResult = await client.UploadWholeFileAsync(
                fileInfo,
                category,
                externalKey,
                progress.Report,
                cancellationToken).ConfigureAwait(false);

            if (!saveResult.Success || saveResult.File is null)
                throw new InvalidOperationException($"Upload failed ({saveResult.Status}).");
            progress.Complete();

            return new UploadResult(
                Mode: "simple",
                FileGuid: saveResult.File?.FileGuid,
                UploadId: null,
                Status: saveResult.Status.ToString(),
                ResponseText: saveResult.ToDisplayJson());
        }

        /// <summary>Hashes the local file and opens a session before scheduling its parts.</summary>
        /// <param name="client">Storage HTTP client used for this operation.</param>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="threads">Requested number of parallel part transfers.</param>
        /// <param name="partSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
        /// <param name="retries">Maximum number of safe retries allowed for each part request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The terminal successful multipart outcome for console display.</returns>
        private static async Task<UploadResult> UploadMultipartAsync(
            FscFileStorageClient client,
            FileInfo fileInfo,
            int threads,
            long partSize,
            int retries,
            CancellationToken cancellationToken)
        {
            Console.WriteLine("Calculating SHA-256...");
            string fullFileSha256;
            using (var hashProgress = new ProgressReporter("Hashing", fileInfo.Length))
            {
                fullFileSha256 = await ComputeSha256Async(fileInfo, hashProgress.Report, cancellationToken).ConfigureAwait(false);
                hashProgress.Complete();
            }

            Console.WriteLine($"SHA-256: {fullFileSha256}");

            var initResult = await client.InitMultipartAsync(
                new InitMultipartUploadRequest(
                    FileName: fileInfo.Name,
                    FileSize: fileInfo.Length,
                    ContentType: ContentTypes.Get(fileInfo.Extension),
                    PartSize: partSize,
                    ExpectedChecksumSha256: fullFileSha256,
                    TenantId: client.Config.TenantId,
                    Metadata: null,
                    ExpiresAtUtc: null),
                cancellationToken).ConfigureAwait(false);

            Console.WriteLine($"UploadId: {initResult.UploadId}");
            Console.WriteLine($"Total parts: {initResult.TotalParts}");

            var statusResult = await UploadPartsAsync(
                client,
                fileInfo,
                initResult,
                threads,
                partSize,
                retries,
                cancellationToken).ConfigureAwait(false);

            return new UploadResult(
                Mode: "multipart",
                FileGuid: statusResult.FileGuid,
                UploadId: statusResult.UploadId,
                Status: statusResult.Status.ToString(),
                ResponseText: statusResult.ToDisplayJson());
        }

        /// <summary>Transfers numbered file slices with a bounded worker count and submits completion after all parts succeed.</summary>
        /// <param name="client">Storage HTTP client used for this operation.</param>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="initResult">Server response identifying the new session and its part layout.</param>
        /// <param name="threads">Requested number of parallel part transfers.</param>
        /// <param name="partSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
        /// <param name="retries">Maximum number of safe retries allowed for each part request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Verified completion metadata after all parts are uploaded.</returns>
        /// <remarks>After failure or cancellation, the coordinator attempts to abort the incomplete session before reporting the error. A completion request is issued only after every part succeeds.</remarks>
        private static async Task<MultipartUploadStatusResult> UploadPartsAsync(
            FscFileStorageClient client,
            FileInfo fileInfo,
            InitMultipartUploadResult initResult,
            int threads,
            long partSize,
            int retries,
            CancellationToken cancellationToken)
        {
            var nextPartNumber = 0;
            var completedParts = 0;
            var uploadTasks = new List<Task>();
            var failures = new List<Exception>();
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var uploadProgress = new ProgressReporter("Uploading", fileInfo.Length);

            for (var worker = 0; worker < Math.Min(threads, initResult.TotalParts); worker++)
            {
                uploadTasks.Add(Task.Run(async () =>
                {
                    while (!linkedCancellation.IsCancellationRequested)
                    {
                        var currentPartNumber = Interlocked.Increment(ref nextPartNumber);

                        if (currentPartNumber > initResult.TotalParts)
                            break;

                        try
                        {
                            await UploadSinglePartWithRetryAsync(
                                client,
                                fileInfo,
                                initResult.UploadId,
                                currentPartNumber,
                                partSize,
                                uploadProgress.Report,
                                retries,
                                linkedCancellation.Token).ConfigureAwait(false);

                            var done = Interlocked.Increment(ref completedParts);

                            Console.WriteLine($"Part {currentPartNumber}/{initResult.TotalParts} uploaded ({done}/{initResult.TotalParts}).");
                        }
                        catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            lock (failures)
                                failures.Add(ex);

                            await linkedCancellation.CancelAsync().ConfigureAwait(false);
                            break;
                        }
                    }
                }));
            }

            await Task.WhenAll(uploadTasks).ConfigureAwait(false);

            if (failures.Count > 0 || cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await client.AbortMultipartAsync(initResult.UploadId, cleanup.Token).ConfigureAwait(false);
                }
                catch
                {
                }

                cancellationToken.ThrowIfCancellationRequested();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
            }

            uploadProgress.Complete();

            Console.WriteLine("Requesting multipart completion...");
            var completeResult = await client.CompleteMultipartAsync(initResult.UploadId, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"Multipart completion operation accepted. Status: {completeResult.Status}");

            return await WaitForMultipartCompletionAsync(
                client,
                initResult.UploadId,
                MultipartCompletionPollDelay,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Polls until assembly finishes, stops on a terminal failure and honors cancellation.</summary>
        /// <param name="client">Storage HTTP client used for this operation.</param>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="delay">Interval between status queries while waiting for completion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The completed session snapshot.</returns>
        private static async Task<MultipartUploadStatusResult> WaitForMultipartCompletionAsync(
            FscFileStorageClient client,
            Guid uploadId,
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            Console.WriteLine($"Waiting for multipart background operation. Delay: {delay.TotalSeconds:0.#} sec.");
            var printed = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var status = await client.GetMultipartStatusAsync(uploadId, cancellationToken).ConfigureAwait(false);
                var line = $"Multipart wait for server: {status.Status}. Parts: {status.TotalParts}.";
                Console.Write("\r" + line.PadRight(Math.Max(printed, line.Length)));
                printed = Math.Max(printed, line.Length);

                switch (status.Status)
                {
                    case MultipartUploadStatus.Completed:
                        Console.WriteLine();
                        Console.WriteLine("Multipart operation completed.");
                        if (!string.IsNullOrWhiteSpace(status.FinalChecksumSha256))
                            Console.WriteLine($"Final SHA-256: {status.FinalChecksumSha256}");
                        if (!string.IsNullOrWhiteSpace(status.RelativePath))
                            Console.WriteLine($"Relative path: {status.RelativePath}");
                        return status;

                    case MultipartUploadStatus.Failed:
                    case MultipartUploadStatus.Aborted:
                    case MultipartUploadStatus.Expired:
                        Console.WriteLine();
                        var reason = string.IsNullOrWhiteSpace(status.ErrorMessage)
                            ? status.Status.ToString()
                            : $"{status.Status}: {status.ErrorMessage}";
                        var retry = status.CanRetryCompletion
                            ? $" Completion can be requested again explicitly for upload {status.UploadId}; it was not retried automatically."
                            : string.Empty;
                        throw new InvalidOperationException($"Multipart operation did not complete successfully. {reason}{retry}");
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Retries a slice only when a typed overload response allows the same part to be reissued.</summary>
        /// <param name="client">Storage HTTP client used for this operation.</param>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="partNumber">One-based index of the part within its multipart session.</param>
        /// <param name="partSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
        /// <param name="onBytesRead">Callback receiving the number of payload bytes read from the local stream.</param>
        /// <param name="retries">Maximum number of safe retries allowed for each part request.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private static async Task UploadSinglePartWithRetryAsync(
            FscFileStorageClient client,
            FileInfo fileInfo,
            Guid uploadId,
            int partNumber,
            long partSize,
            Action<long> onBytesRead,
            int retries,
            CancellationToken cancellationToken)
        {
            var attempt = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;

                try
                {
                    await client.UploadPartAsync(
                        fileInfo,
                        uploadId,
                        partNumber,
                        partSize,
                        onBytesRead,
                        cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (TransferRejectedException ex) when (attempt <= retries)
                {
                    var delay = TransferRetry.Delay(attempt, ex.RetryAfter);
                    if (delay > TimeSpan.FromSeconds(30)) throw;
                    Console.WriteLine($"Part {partNumber} failed on attempt {attempt}. Retrying in {delay.TotalMilliseconds:0} ms...");
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Hashes a local file incrementally and reports bytes consumed while reading it.</summary>
        /// <param name="fileInfo">Local file to read for the upload or checksum operation.</param>
        /// <param name="onBytesRead">Callback receiving the number of payload bytes read from the local stream.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The hexadecimal SHA-256 digest of the local file.</returns>
        private static async Task<string> ComputeSha256Async(FileInfo fileInfo, Action<long> onBytesRead, CancellationToken cancellationToken)
        {
            const int BufferSize = 1024 * 1024 * 4; // 4 MB
            const long ProgressStep = 64L * 1024 * 1024; // 64 MB

            await using var stream = new FileStream(
                fileInfo.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: BufferSize,
                options: FileOptions.SequentialScan);

            using var sha256 = SHA256.Create();

            var buffer = new byte[BufferSize];
            long totalRead = 0;
            long lastProgress = 0;

            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                                       .ConfigureAwait(false);
                if (read == 0)
                    break;

                totalRead += read;

                sha256.TransformBlock(buffer, 0, read, null, 0);

                if (onBytesRead != null && totalRead - lastProgress >= ProgressStep)
                {
                    onBytesRead(totalRead - lastProgress);
                    lastProgress = totalRead;
                }

                if (cancellationToken.IsCancellationRequested)
                    break;
            }

            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            onBytesRead?.Invoke(totalRead);

            return Convert.ToHexString(sha256.Hash!);

            //await using var stream = new ProgressReadStream(
            //    new FileStream(
            //        fileInfo.FullName,
            //        FileMode.Open,
            //        FileAccess.Read,
            //        FileShare.Read,
            //        bufferSize: 1024 * 128,
            //        options: FileOptions.Asynchronous | FileOptions.SequentialScan),
            //    onBytesRead);

            //using var sha256 = SHA256.Create();
            //var hash = await sha256.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
            //return Convert.ToHexString(hash);
        }

        /// <summary>Selects a part size constrained by server bounds, part count and desired parallelism.</summary>
        /// <param name="fileSize">File content length in bytes.</param>
        /// <param name="threadCount">Desired degree of parallelism used to choose the part size.</param>
        /// <param name="capabilities">Upload policy advertised by the storage server.</param>
        /// <returns>Selected part length in bytes.</returns>
        public static long CalculateOptimalPartSize(long fileSize, int threadCount, MultipartUploadCapabilities capabilities)
        {
            ArgumentNullException.ThrowIfNull(capabilities);
            if (fileSize <= 0 || threadCount <= 0)
                throw new ArgumentOutOfRangeException(fileSize <= 0 ? nameof(fileSize) : nameof(threadCount));
            if (capabilities.MinPartSizeBytes <= 0 || capabilities.MaxPartSizeBytes < capabilities.MinPartSizeBytes || capabilities.MaxParts <= 0)
                throw new ArgumentException("The service returned invalid multipart capabilities.", nameof(capabilities));
            static long CeilingDivide(long value, long divisor) => value / divisor + (value % divisor == 0 ? 0 : 1);
            var requiredByCount = CeilingDivide(fileSize, capabilities.MaxParts);
            if (requiredByCount > capabilities.MaxPartSizeBytes)
                throw new ArgumentException("The file exceeds the service's maximum multipart capacity.", nameof(fileSize));
            var targetPartCount = Math.Min((long)capabilities.MaxParts, Math.Max((long)threadCount * 6, 12));
            var target = CeilingDivide(fileSize, targetPartCount);
            return Math.Min(capabilities.MaxPartSizeBytes, Math.Max(capabilities.MinPartSizeBytes, Math.Max(requiredByCount, target)));

        }
    }

    /// <summary>Carries the user-visible outcome and wire response for either transfer mode.</summary>
    /// <param name="Mode">Upload flow used to produce the result.</param>
    /// <param name="FileGuid">Public file identifier used for reads and deletes after publication.</param>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="ResponseText">Serialized response body prepared for console display.</param>
    internal sealed record UploadResult(
        string Mode,
        Guid? FileGuid,
        Guid? UploadId,
        string? Status,
        string ResponseText)
    {
        /// <summary>Formats transfer identifiers, state and response data for standard output.</summary>
        /// <returns>Multiline message containing the transfer outcome.</returns>
        public string ToDisplayString()
        {
            var builder = new StringBuilder();
            builder.AppendLine($"Mode: {Mode}");
            if (FileGuid.HasValue)
                builder.AppendLine($"FileGuid: {FileGuid}");
            if (UploadId.HasValue)
                builder.AppendLine($"UploadId: {UploadId}");
            if (!string.IsNullOrWhiteSpace(Status))
                builder.AppendLine($"Status: {Status}");
            builder.AppendLine("Response:");
            builder.AppendLine(ResponseText);
            return builder.ToString();
        }
    }

    /// <summary>Samples byte counts while an upload or checksum computation is running.</summary>
    internal sealed class ProgressReporter : IDisposable
    {
        /// <summary>Operation label displayed beside progress counters.</summary>
        private readonly string _label;
        /// <summary>Target byte count used to calculate the displayed fraction.</summary>
        private readonly long _totalBytes;
        /// <summary>Elapsed-time measurement used to estimate throughput.</summary>
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        /// <summary>Timer that requests progress rendering during the operation.</summary>
        private readonly Timer _timer;
        /// <summary>Accumulated byte count updated by transfer workers.</summary>
        private long _completedBytes;
        /// <summary>Width used to clear a prior console progress line.</summary>
        private int _printed;

        /// <summary>Initializes a new instance of the ProgressReporter class.</summary>
        /// <param name="label">Operation name shown beside the progress figures.</param>
        /// <param name="totalBytes">Target total bytes expected to be processed.</param>
        public ProgressReporter(string label, long totalBytes)
        {
            _label = label;
            _totalBytes = Math.Max(1, totalBytes);
            _timer = new Timer(_ => PrintProgress(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(500));
        }

        /// <summary>Adds bytes read by transfer workers to the current progress total.</summary>
        /// <param name="bytes">File bytes to upload or byte count to format, according to the operation.</param>
        public void Report(long bytes)
        {
            Interlocked.Add(ref _completedBytes, bytes);
        }

        /// <summary>Renders the completed progress line and moves to the next console line.</summary>
        public void Complete()
        {
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _stopwatch.Stop();
            Interlocked.Exchange(ref _completedBytes, _totalBytes);
            PrintProgress(final: true);
        }

        /// <summary>Stops periodic progress updates by disposing the timer.</summary>
        public void Dispose()
        {
            _timer.Dispose();
        }

        /// <summary>Renders estimated progress, speed and time remaining from the current counters.</summary>
        /// <param name="final">Whether this progress line should use the completed display format.</param>
        private void PrintProgress(bool final = false)
        {
            var completed = Math.Min(Interlocked.Read(ref _completedBytes), _totalBytes);
            var elapsedSeconds = Math.Max(_stopwatch.Elapsed.TotalSeconds, 0.001d);
            var percent = completed * 100d / _totalBytes;
            var speedBytesPerSecond = completed / elapsedSeconds;
            var remainingBytes = Math.Max(0, _totalBytes - completed);
            var eta = speedBytesPerSecond <= 0.1
                ? "--:--:--"
                : FormatEta(TimeSpan.FromSeconds(remainingBytes / speedBytesPerSecond));
            var line = $"{_label}: {percent:0.0}% ({SizeFormatter.Format(completed)}/{SizeFormatter.Format(_totalBytes)}) at {SizeFormatter.Format((long)speedBytesPerSecond)}/s, ETA {eta}";

            lock (Console.Out)
            {
                Console.Write("\r" + line.PadRight(Math.Max(_printed, line.Length)));
                _printed = Math.Max(_printed, line.Length);
                if (final)
                    Console.WriteLine();
            }
        }

        /// <summary>Formats the estimated remaining duration for the progress line.</summary>
        /// <param name="value">Estimated remaining duration to format.</param>
        /// <returns>Compact duration used in the progress line.</returns>
        private static string FormatEta(TimeSpan value)
        {
            if (value.TotalHours >= 1)
                return value.ToString(@"hh\:mm\:ss");

            return value.ToString(@"mm\:ss");
        }
    }
}

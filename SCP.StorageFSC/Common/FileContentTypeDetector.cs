// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Buffers;
using System.Globalization;

namespace scp.filestorage.Common
{
    /// <summary>Identifies the evidence used to classify the reported media type.</summary>
    public enum FileContentTypeDetectionSource
    {
        /// <summary>The media type was identified from a recognized byte prefix.</summary>
        MagicBytes,
        /// <summary>The media type was identified from the file extension.</summary>
        Extension,
        /// <summary>The sample matched the detector's text heuristic without a more specific media type.</summary>
        TextHeuristic,
        /// <summary>The detector used the default binary type because it found no better match.</summary>
        Fallback
    }

    /// <summary>Carries the classified media type and the evidence that produced it.</summary>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="DetectedExtension">File extension inferred or normalized by the detector, when available.</param>
    /// <param name="Source">Kind of validation evidence used to classify the content.</param>
    /// <param name="Reason">Description of the classification rule that produced the result.</param>
    public sealed record FileContentTypeDetectionResult(
        string ContentType,
        string? DetectedExtension,
        FileContentTypeDetectionSource Source,
        string Reason);

    /// <summary>Classifies a file using its byte signature, named extension and text heuristic in priority order.</summary>
    public static class FileContentTypeDetector
    {
        /// <summary>Binary media type returned when no specific classification is available.</summary>
        public const string DefaultContentType = "application/octet-stream";

        /// <summary>Case-insensitive lookup from known file extensions to media type names.</summary>
        private static readonly IReadOnlyDictionary<string, string> ExtensionContentTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [".txt"] = "text/plain",
                [".log"] = "text/plain",
                [".csv"] = "text/csv",
                [".json"] = "application/json",
                [".xml"] = "application/xml",
                [".html"] = "text/html",
                [".htm"] = "text/html",
                [".css"] = "text/css",
                [".js"] = "application/javascript",
                [".ts"] = "text/typescript",
                [".md"] = "text/markdown",
                [".yaml"] = "application/yaml",
                [".yml"] = "application/yaml",
                [".pdf"] = "application/pdf",
                [".jpg"] = "image/jpeg",
                [".jpeg"] = "image/jpeg",
                [".png"] = "image/png",
                [".gif"] = "image/gif",
                [".webp"] = "image/webp",
                [".bmp"] = "image/bmp",
                [".tif"] = "image/tiff",
                [".tiff"] = "image/tiff",
                [".svg"] = "image/svg+xml",
                [".zip"] = "application/zip",
                [".7z"] = "application/x-7z-compressed",
                [".rar"] = "application/vnd.rar",
                [".gz"] = "application/gzip",
                [".mp4"] = "video/mp4",
                [".mkv"] = "video/x-matroska",
                [".mov"] = "video/quicktime",
                [".webm"] = "video/webm",
                [".mp3"] = "audio/mpeg",
                [".ogg"] = "audio/ogg",
                [".wav"] = "audio/wav",
                [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation"
            };

        /// <summary>Prefers a recognized byte signature, then extension, text heuristic and the binary fallback.</summary>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <param name="header">Initial content sample examined by the classification rules.</param>
        /// <returns>Detected media type, matched evidence and the extension when available.</returns>
        public static FileContentTypeDetectionResult Detect(
            string? fileName,
            ReadOnlySpan<byte> header)
        {
            var magicResult = DetectByMagicBytes(header);
            if (magicResult is not null)
                return magicResult;

            var extension = GetNormalizedExtension(fileName);
            if (extension is not null &&
                ExtensionContentTypes.TryGetValue(extension, out var contentType))
            {
                return new FileContentTypeDetectionResult(
                    contentType,
                    extension,
                    FileContentTypeDetectionSource.Extension,
                    $"Content type detected by extension '{extension}'.");
            }

            if (LooksLikeText(header))
            {
                return new FileContentTypeDetectionResult(
                    "text/plain",
                    extension,
                    FileContentTypeDetectionSource.TextHeuristic,
                    "Header looks like text data.");
            }

            return new FileContentTypeDetectionResult(
                DefaultContentType,
                extension,
                FileContentTypeDetectionSource.Fallback,
                "Content type could not be detected.");
        }

        /// <summary>Reads a bounded header sample before applying the file classification rules.</summary>
        /// <param name="filePath">Path to the local file to sample for classification.</param>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <param name="headerSize">Maximum byte count to read for the classification sample.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Media classification based on the sampled bytes and optional name.</returns>
        public static async Task<FileContentTypeDetectionResult> DetectAsync(
            string filePath,
            string? fileName,
            int headerSize = 4096,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: headerSize,
                useAsync: true);

            return await DetectAsync(stream, fileName, headerSize, cancellationToken);
        }

        /// <summary>Reads a bounded header sample before applying the file classification rules.</summary>
        /// <param name="stream">Caller-supplied readable stream from which the header sample is collected.</param>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <param name="headerSize">Maximum byte count to read for the classification sample.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Media classification based on the sampled bytes and optional name.</returns>
        public static async Task<FileContentTypeDetectionResult> DetectAsync(
            Stream stream,
            string? fileName,
            int headerSize = 4096,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(stream);

            var rented = ArrayPool<byte>.Shared.Rent(headerSize);

            try
            {
                var originalPosition = stream.CanSeek ? stream.Position : (long?)null;

                var read = await stream.ReadAsync(
                    rented.AsMemory(0, headerSize),
                    cancellationToken);

                if (originalPosition.HasValue)
                    stream.Position = originalPosition.Value;

                return Detect(fileName, rented.AsSpan(0, read));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>Extracts the normalized extension used to look up media types.</summary>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <returns>The normalized extension, or null when none is available.</returns>
        private static string? GetNormalizedExtension(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return null;

            var extension = Path.GetExtension(fileName);

            return string.IsNullOrWhiteSpace(extension)
                ? null
                : extension.ToLower(CultureInfo.InvariantCulture);
        }

        /// <summary>Attempts to identify the media type by comparing the beginning of the file with known binary signatures.</summary>
        /// <param name="h">Initial file bytes matched against known format signatures.</param>
        /// <returns>Classification for a recognized file signature, or null when none matches.</returns>
        private static FileContentTypeDetectionResult? DetectByMagicBytes(ReadOnlySpan<byte> h)
        {
            if (h.Length >= 4 && h[..4].SequenceEqual("%PDF"u8))
                return Magic("application/pdf", ".pdf", "PDF header detected.");

            if (h.Length >= 2 && h[0] == 0xFF && h[1] == 0xD8)
                return Magic("image/jpeg", ".jpg", "JPEG header detected.");

            if (h.Length >= 8 && h[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
                return Magic("image/png", ".png", "PNG header detected.");

            if (h.Length >= 12 &&
                h[..4].SequenceEqual("RIFF"u8) &&
                h[8..12].SequenceEqual("WEBP"u8))
                return Magic("image/webp", ".webp", "WEBP header detected.");

            if (h.Length >= 6 &&
                (h[..6].SequenceEqual("GIF87a"u8) || h[..6].SequenceEqual("GIF89a"u8)))
                return Magic("image/gif", ".gif", "GIF header detected.");

            if (h.Length >= 2 && h[..2].SequenceEqual("BM"u8))
                return Magic("image/bmp", ".bmp", "BMP header detected.");

            if (h.Length >= 4 &&
                (h[..4].SequenceEqual(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) ||
                 h[..4].SequenceEqual(new byte[] { 0x4D, 0x4D, 0x00, 0x2A })))
                return Magic("image/tiff", ".tiff", "TIFF header detected.");

            if (h.Length >= 4 && h[..4].SequenceEqual("PK\x03\x04"u8))
                return Magic("application/zip", ".zip", "ZIP header detected.");

            if (h.Length >= 6 && h[..6].SequenceEqual(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
                return Magic("application/x-7z-compressed", ".7z", "7z header detected.");

            if (h.Length >= 7 && h[..7].SequenceEqual(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 }))
                return Magic("application/vnd.rar", ".rar", "RAR header detected.");

            if (h.Length >= 2 && h[0] == 0x1F && h[1] == 0x8B)
                return Magic("application/gzip", ".gz", "GZip header detected.");

            if (h.Length >= 12 &&
                h[4..8].SequenceEqual("ftyp"u8))
                return Magic("video/mp4", ".mp4", "ISO base media header detected.");

            return null;

            static FileContentTypeDetectionResult Magic(
                string contentType,
                string extension,
                string reason)
            {
                return new FileContentTypeDetectionResult(
                    contentType,
                    extension,
                    FileContentTypeDetectionSource.MagicBytes,
                    reason);
            }
        }

        /// <summary>Evaluates whether the sampled byte values resemble text rather than binary data.</summary>
        /// <param name="data">Sampled file bytes evaluated by the text heuristic.</param>
        /// <returns>True when the sample meets the detector's text heuristic.</returns>
        private static bool LooksLikeText(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty)
                return false;

            var controlCharacters = 0;
            var printableCharacters = 0;
            var inspected = Math.Min(data.Length, 1024);

            for (var i = 0; i < inspected; i++)
            {
                var b = data[i];

                if (b == 0)
                    return false;

                if (b is 9 or 10 or 13)
                {
                    printableCharacters++;
                    continue;
                }

                if (b >= 32 && b <= 126)
                {
                    printableCharacters++;
                    continue;
                }

                if (b >= 0xC2)
                {
                    printableCharacters++;
                    continue;
                }

                if (b < 32)
                    controlCharacters++;
            }

            return printableCharacters > 0 &&
                   controlCharacters <= inspected * 0.05;
        }
    }
}

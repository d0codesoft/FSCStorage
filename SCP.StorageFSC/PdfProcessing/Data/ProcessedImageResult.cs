// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.PdfProcessing.Data
{
    /// <summary>Carries the encoded JPEG and destination page dimensions for a transformed page.</summary>
    public sealed class ProcessedImageResult
    {
        /// <summary>Gets or sets the JPEG-encoded content to draw on the output page.</summary>
        public required byte[] JpegBytes { get; init; }
        /// <summary>Gets or sets the width of the image in pixels.</summary>
        public required int WidthPixels { get; init; }
        /// <summary>Gets or sets the height of the image in pixels.</summary>
        public required int HeightPixels { get; init; }

        /// <summary>Gets or sets the target PDF page width in points.</summary>
        public required int PageWidthPoints { get; init; }
        /// <summary>Gets or sets the target PDF page height in points.</summary>
        public required int PageHeightPoints { get; init; }
    }
}

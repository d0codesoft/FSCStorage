// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.PdfProcessing.Data
{
    /// <summary>Carries rendered page pixels and their physical PDF dimensions for downstream image processing.</summary>
    public sealed class RasterPageImage
    {
        /// <summary>Gets or sets the width of the image in pixels.</summary>
        public required int WidthPixels { get; init; }
        /// <summary>Gets or sets the height of the image in pixels.</summary>
        public required int HeightPixels { get; init; }

        /// <summary>
        /// The size of the original PDF page in points (1/72 inch).
        /// Needed to preserve the physical size of the page in the new PDF.
        /// </summary>
        public required int PageWidthPoints { get; init; }
        /// <summary>Gets or sets the target PDF page height in points.</summary>
        public required int PageHeightPoints { get; init; }

        /// <summary>
        /// BGRA raw bytes obtained from Docnet.
        /// </summary>
        public required byte[] BgraBytes { get; init; }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.PdfProcessing.Data
{
    /// <summary>Configures which PDF pages are processed and how their images are generated.</summary>
    public sealed class PdfTransformOptions
    {
        /// <summary>Gets or sets the requested raster resolution in dots per inch.</summary>
        public int TargetDpi { get; set; } = 150;
        /// <summary>Gets or sets whether the image processor should produce grayscale output.</summary>
        public bool ConvertToGrayscale { get; set; } = true;
        /// <summary>Gets or sets the quality setting passed to JPEG encoding.</summary>
        public int JpegQuality { get; set; } = 70;

        /// <summary>
        /// If true, pages with noticeable text can be skipped,
        /// to avoid degrading the quality of a "normal" text PDF.
        /// </summary>
        public bool SkipPagesWithText { get; set; } = true;

        /// <summary>
        /// If true, only image-like/scanned-like pages will be processed.
        /// </summary>
        public bool ProcessOnlyImageLikePages { get; set; } = true;

        /// <summary>
        /// Additional restriction on the size of the resulting raster image.
        /// Usually null/null and TargetDpi is sufficient.
        /// </summary>
        public int? MaxWidth { get; set; }
        /// <summary>Gets or sets the maximum processed raster height in pixels.</summary>
        public int? MaxHeight { get; set; }
    }
}

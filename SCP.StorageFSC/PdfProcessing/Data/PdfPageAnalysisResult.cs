// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.PdfProcessing.Data
{
    /// <summary>Records the text and raster findings for one analyzed PDF page.</summary>
    public sealed class PdfPageAnalysisResult
    {
        /// <summary>Gets or sets the zero-based index of the page within its PDF.</summary>
        public required int PageIndex { get; init; }
        /// <summary>Gets or sets the one-based number used when displaying the page to a reader.</summary>
        public required int PageNumber { get; init; }

        /// <summary>Gets or sets the PDF page width in points.</summary>
        public required int WidthPoints { get; init; }
        /// <summary>Gets or sets the PDF page height in points.</summary>
        public required int HeightPoints { get; init; }

        /// <summary>Gets or sets whether the analysis recognized extractable text on the page.</summary>
        public bool HasText { get; init; }
        /// <summary>Gets or sets the number of characters returned by the PDF text reader.</summary>
        public int CharacterCount { get; init; }
        /// <summary>Gets or sets the number of extracted characters other than whitespace.</summary>
        public int NonWhitespaceCharacterCount { get; init; }
        /// <summary>Gets or sets the number of word-like groups identified in extracted text.</summary>
        public int WordLikeTokenCount { get; init; }

        /// <summary>
        /// Not "exactly embedded images in PDF", but a practical feature:
        /// the page looks like raster/scanned visual content.
        /// </summary>
        public bool HasImageLikeContent { get; init; }

        /// <summary>
        /// The page has visible content after rendering.
        /// </summary>
        public bool HasVisibleContent { get; init; }

        /// <summary>
        /// 0..1, the higher the value, the more the page is "inked" with non-white pixels.
        /// </summary>
        public double InkCoverage { get; init; }

        /// <summary>
        /// 0..1, the higher the value, the more shades/variability.
        /// For scans and photos, this is usually higher than for a blank page.
        /// </summary>
        public double VisualComplexity { get; init; }

        /// <summary>
        /// Practical flag: the page looks like a scan/image and is less suitable
        /// for text-oriented processing.
        /// </summary>
        public bool LooksLikeScannedPage { get; init; }

        /// <summary>Gets or sets the limited excerpt retained from the extracted text.</summary>
        public string? ExtractedTextPreview { get; init; }
    }
}

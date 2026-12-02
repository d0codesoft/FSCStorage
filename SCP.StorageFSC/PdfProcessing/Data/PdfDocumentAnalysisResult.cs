// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.PdfProcessing.Data
{
    /// <summary>Aggregates findings from PDF pages for conversion decisions.</summary>
    public sealed class PdfDocumentAnalysisResult
    {
        /// <summary>Gets or sets the local source PDF path recorded for the analysis result.</summary>
        public required string SourcePath { get; init; }
        /// <summary>Gets or sets the number of pages in the analyzed document.</summary>
        public required int PageCount { get; init; }
        /// <summary>Gets or sets the individual page analysis records returned for the document.</summary>
        public required IReadOnlyList<PdfPageAnalysisResult> Pages { get; init; }

        /// <summary>Gets whether any page reports extracted text.</summary>
        public bool HasAnyText => Pages.Any(p => p.HasText);
        /// <summary>Gets whether any page meets the heuristic for image-like content.</summary>
        public bool HasAnyImageLikeContent => Pages.Any(p => p.HasImageLikeContent);
        /// <summary>Gets whether scan-like pages account for at least 60 percent of the analyzed pages.</summary>
        public bool LooksMostlyScanned => Pages.Count > 0 && Pages.Count(p => p.LooksLikeScannedPage) >= Math.Ceiling(Pages.Count * 0.6);

        /// <summary>Gets whether the document is nonempty and every page either lacks text or looks scanned.</summary>
        public bool IsGoodCandidateForRasterGrayscaleConversion =>
            Pages.Count > 0 &&
            Pages.All(p => !p.HasText || p.LooksLikeScannedPage);

        /// <summary>Summarizes page counts and scan-like classifications as diagnostic text.</summary>
        /// <returns>Text containing the aggregate page counts and conversion classification.</returns>
        public string BuildSummary()
        {
            var textPages = Pages.Count(p => p.HasText);
            var imageLikePages = Pages.Count(p => p.HasImageLikeContent);
            var scannedPages = Pages.Count(p => p.LooksLikeScannedPage);

            return $"Pages={PageCount}, TextPages={textPages}, ImageLikePages={imageLikePages}, ScannedLikePages={scannedPages}, LooksMostlyScanned={LooksMostlyScanned}, GoodCandidate={IsGoodCandidateForRasterGrayscaleConversion}";
        }
    }
}

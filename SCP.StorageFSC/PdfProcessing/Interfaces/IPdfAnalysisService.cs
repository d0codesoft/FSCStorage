// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.PdfProcessing.Data;

namespace scp.filestorage.PdfProcessing.Interfaces
{
    /// <summary>Defines analysis of PDF text and image-like content and conversion of selected pages.</summary>
    public interface IPdfAnalysisService
    {
        /// <summary>Analyzes the document and returns findings for each page.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="options">Optional text and raster heuristics for document analysis.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Findings for the document and each analyzed page.</returns>
        Task<PdfDocumentAnalysisResult> AnalyzeAsync(
            string pdfPath,
            PdfAnalysisOptions? options = null,
            CancellationToken cancellationToken = default);

        /// <summary>Checks whether a selected page contains extracted text.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True when the selected page has extracted text.</returns>
        Task<bool> PageHasTextAsync(
            string pdfPath,
            int pageIndex,
            CancellationToken cancellationToken = default);

        /// <summary>Evaluates a page using the configured image-content heuristics.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="options">Optional text and raster heuristics for page analysis.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True when the selected page meets the image-content heuristic.</returns>
        Task<bool> PageHasImageLikeContentAsync(
            string pdfPath,
            int pageIndex,
            PdfAnalysisOptions? options = null,
            CancellationToken cancellationToken = default);

        /// <summary>Writes a converted PDF to the supplied destination path.</summary>
        /// <param name="inputPdfPath">Path to the existing PDF to convert.</param>
        /// <param name="outputPdfPath">Path at which to write the transformed PDF.</param>
        /// <param name="transformOptions">Page selection and image output settings for the conversion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task ConvertPdfAsync(
            string inputPdfPath,
            string outputPdfPath,
            PdfTransformOptions transformOptions,
            CancellationToken cancellationToken = default);
    }
}

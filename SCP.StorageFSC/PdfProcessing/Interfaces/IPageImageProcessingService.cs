// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.PdfProcessing.Data;

namespace scp.filestorage.PdfProcessing.Interfaces
{
    /// <summary>Defines conversion of a rendered PDF page to an image ready for insertion into a PDF.</summary>
    public interface IPageImageProcessingService
    {
        /// <summary>Transforms the supplied raster page using the chosen output settings.</summary>
        /// <param name="input">Rendered page raster and its original PDF dimensions.</param>
        /// <param name="options">Output dimensions, color and encoding settings for the transformed page.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Encoded image and dimensions used to insert the page into the output PDF.</returns>
        Task<ProcessedImageResult> ProcessAsync(
            RasterPageImage input,
            PdfTransformOptions options,
            CancellationToken cancellationToken = default);
    }
}

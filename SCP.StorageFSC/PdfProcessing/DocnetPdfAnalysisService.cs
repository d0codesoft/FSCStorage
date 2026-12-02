// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Docnet.Core;
using Docnet.Core.Models;
using SkiaSharp;
using scp.filestorage.PdfProcessing.Data;
using scp.filestorage.PdfProcessing.Interfaces;
using System.Text.RegularExpressions;

namespace scp.filestorage.PdfProcessing
{
    /// <summary>Analyzes PDF page content and rewrites selected pages with the configured raster processor.</summary>
    public sealed class DocnetPdfAnalysisService : IPdfAnalysisService
    {
        /// <summary>Semaphore that serializes access to the native PDF reader.</summary>
        private static readonly SemaphoreSlim PdfiumLock = new(1, 1);

        /// <summary>Processor that transforms rendered page pixels into JPEG output.</summary>
        private readonly IPageImageProcessingService _imageProcessingService;

        /// <summary>Initializes a new instance of the DocnetPdfAnalysisService class.</summary>
        /// <param name="imageProcessingService">Processor used to convert rendered pages into JPEG content.</param>
        public DocnetPdfAnalysisService(IPageImageProcessingService imageProcessingService)
        {
            _imageProcessingService = imageProcessingService;
        }

        /// <summary>Loads a PDF, inspects its pages in order and aggregates the per-page findings.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="options">Optional text and raster heuristics for the document analysis.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Analysis results for all pages in the source document.</returns>
        public async Task<PdfDocumentAnalysisResult> AnalyzeAsync(
            string pdfPath,
            PdfAnalysisOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            options ??= new PdfAnalysisOptions();
            ValidateInputFile(pdfPath);

            await PdfiumLock.WaitAsync(cancellationToken);
            try
            {
                using var docReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(1.0));
                int pageCount = docReader.GetPageCount();

                var pages = new List<PdfPageAnalysisResult>(pageCount);

                for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var page = AnalyzePageInternal(pdfPath, pageIndex, options);
                    pages.Add(page);
                }

                return new PdfDocumentAnalysisResult
                {
                    SourcePath = pdfPath,
                    PageCount = pageCount,
                    Pages = pages
                };
            }
            finally
            {
                PdfiumLock.Release();
            }
        }

        /// <summary>Checks whether the selected PDF page exposes extracted text.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True when text extraction identifies text on the requested page.</returns>
        public async Task<bool> PageHasTextAsync(
            string pdfPath,
            int pageIndex,
            CancellationToken cancellationToken = default)
        {
            var result = await AnalyzeAsync(
                pdfPath,
                new PdfAnalysisOptions(),
                cancellationToken);

            ValidatePageIndex(pageIndex, result.PageCount);
            return result.Pages[pageIndex].HasText;
        }

        /// <summary>Checks the selected page against the raster content heuristics.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="options">Optional text and raster heuristics for the page analysis.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True when the page passes the image-content heuristic.</returns>
        public async Task<bool> PageHasImageLikeContentAsync(
            string pdfPath,
            int pageIndex,
            PdfAnalysisOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            options ??= new PdfAnalysisOptions();

            var result = await AnalyzeAsync(pdfPath, options, cancellationToken);
            ValidatePageIndex(pageIndex, result.PageCount);
            return result.Pages[pageIndex].HasImageLikeContent;
        }

        /// <summary>Writes a destination PDF using the requested page rendering and image processing options.</summary>
        /// <param name="inputPdfPath">Path to the existing PDF to convert.</param>
        /// <param name="outputPdfPath">Path at which to write the transformed PDF.</param>
        /// <param name="transformOptions">Page selection and image output settings for the conversion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async Task ConvertPdfAsync(
            string inputPdfPath,
            string outputPdfPath,
            PdfTransformOptions transformOptions,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(transformOptions);
            ValidateInputFile(inputPdfPath);

            var analysis = await AnalyzeAsync(
                inputPdfPath,
                new PdfAnalysisOptions(),
                cancellationToken);

            await PdfiumLock.WaitAsync(cancellationToken);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPdfPath))!);
                using var outPdf = SKDocument.CreatePdf(outputPdfPath)
                    ?? throw new InvalidOperationException("Failed to create output PDF.");

                for (int pageIndex = 0; pageIndex < analysis.PageCount; pageIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var pageInfo = analysis.Pages[pageIndex];

                    bool shouldProcess = ShouldProcessPage(pageInfo, transformOptions);

                    if (!shouldProcess)
                    {
                        // Даже если не преобразуем, страница всё равно должна попасть в новый PDF.
                        // Мы её просто рендерим без grayscale и с более щадящими параметрами.
                        var passthroughOptions = new PdfTransformOptions
                        {
                            TargetDpi = transformOptions.TargetDpi,
                            ConvertToGrayscale = false,
                            JpegQuality = Math.Max(transformOptions.JpegQuality, 85),
                            SkipPagesWithText = false,
                            ProcessOnlyImageLikePages = false,
                            MaxWidth = transformOptions.MaxWidth,
                            MaxHeight = transformOptions.MaxHeight
                        };

                        var raster = RenderPageToRaster(
                            inputPdfPath,
                            pageIndex,
                            pageInfo.WidthPoints,
                            pageInfo.HeightPoints,
                            transformOptions.TargetDpi);

                        var processed = await _imageProcessingService.ProcessAsync(
                            raster,
                            passthroughOptions,
                            cancellationToken);

                        AddJpegPage(outPdf, processed);
                        continue;
                    }

                    var pageRaster = RenderPageToRaster(
                        inputPdfPath,
                        pageIndex,
                        pageInfo.WidthPoints,
                        pageInfo.HeightPoints,
                        transformOptions.TargetDpi);

                    var transformed = await _imageProcessingService.ProcessAsync(
                        pageRaster,
                        transformOptions,
                        cancellationToken);

                    AddJpegPage(outPdf, transformed);
                }

                outPdf.Close();
            }
            finally
            {
                PdfiumLock.Release();
            }
        }

        /// <summary>Applies the text and image-filter settings when deciding whether to process a page.</summary>
        /// <param name="page">Analysis results used to decide whether to process the page.</param>
        /// <param name="options">Page selection settings for the requested PDF transformation.</param>
        /// <returns>True when the page matches the selected transformation options.</returns>
        private static bool ShouldProcessPage(PdfPageAnalysisResult page, PdfTransformOptions options)
        {
            if (options.SkipPagesWithText && page.HasText && !page.LooksLikeScannedPage)
                return false;

            if (options.ProcessOnlyImageLikePages && !page.HasImageLikeContent && !page.LooksLikeScannedPage)
                return false;

            return true;
        }

        /// <summary>Collects extracted text and raster measurements from the specified page.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="options">Text and raster thresholds used to classify the selected page.</param>
        /// <returns>Text and raster measurements for the selected page.</returns>
        private static PdfPageAnalysisResult AnalyzePageInternal(
            string pdfPath,
            int pageIndex,
            PdfAnalysisOptions options)
        {
            using var pageMetaReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(1.0));
            using var pageReader = pageMetaReader.GetPageReader(pageIndex);

            int widthPoints = pageReader.GetPageWidth();
            int heightPoints = pageReader.GetPageHeight();

            string text = pageReader.GetText() ?? string.Empty;
            int charCount = text.Length;
            int nonWhitespace = text.Count(c => !char.IsWhiteSpace(c));
            int wordLikeTokenCount = Regex.Matches(text, @"\p{L}[\p{L}\p{N}\-_/]*").Count;
            bool hasText = nonWhitespace > 0;

            int renderWidth = PointsToPixels(widthPoints, options.AnalysisDpi);
            int renderHeight = PointsToPixels(heightPoints, options.AnalysisDpi);
            ValidateRasterDimensions(renderWidth, renderHeight);

            using var imageDocReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(options.AnalysisDpi / 72d));
            using var imagePageReader = imageDocReader.GetPageReader(pageIndex);
            ValidateRasterDimensions(imagePageReader.GetPageWidth(), imagePageReader.GetPageHeight());

            var rawBytes = imagePageReader.GetImage(default(RenderFlags));

            var visual = AnalyzeRasterBytes(rawBytes);

            bool hasVisibleContent = visual.InkCoverage >= options.MinInkCoverageForVisibleContent;

            bool hasImageLikeContent =
                hasVisibleContent &&
                (
                    !hasText ||
                    visual.InkCoverage >= options.MinInkCoverageForImageLikePage ||
                    visual.VisualComplexity >= options.MinVisualComplexityForImageLikePage
                );

            bool looksLikeScannedPage =
                !hasText &&
                hasVisibleContent &&
                (
                    visual.InkCoverage >= options.MinInkCoverageForImageLikePage ||
                    visual.VisualComplexity >= options.MinVisualComplexityForImageLikePage
                );

            return new PdfPageAnalysisResult
            {
                PageIndex = pageIndex,
                PageNumber = pageIndex + 1,
                WidthPoints = widthPoints,
                HeightPoints = heightPoints,
                HasText = hasText,
                CharacterCount = charCount,
                NonWhitespaceCharacterCount = nonWhitespace,
                WordLikeTokenCount = wordLikeTokenCount,
                HasVisibleContent = hasVisibleContent,
                HasImageLikeContent = hasImageLikeContent,
                InkCoverage = visual.InkCoverage,
                VisualComplexity = visual.VisualComplexity,
                LooksLikeScannedPage = looksLikeScannedPage,
                ExtractedTextPreview = string.IsNullOrWhiteSpace(text)
                    ? null
                    : text.Length <= options.TextPreviewLength
                        ? text
                        : text[..options.TextPreviewLength]
            };
        }

        /// <summary>Renders a selected page to a BGRA buffer at the requested resolution after dimension validation.</summary>
        /// <param name="pdfPath">Path to the PDF to inspect or render.</param>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="pageWidthPoints">Original PDF page width in points.</param>
        /// <param name="pageHeightPoints">Original PDF page height in points.</param>
        /// <param name="targetDpi">Resolution for the rendered page, in dots per inch.</param>
        /// <returns>Rendered page bytes, raster dimensions and corresponding PDF dimensions.</returns>
        private static RasterPageImage RenderPageToRaster(
            string pdfPath,
            int pageIndex,
            int pageWidthPoints,
            int pageHeightPoints,
            int targetDpi)
        {
            int pixelWidth = PointsToPixels(pageWidthPoints, targetDpi);
            int pixelHeight = PointsToPixels(pageHeightPoints, targetDpi);
            ValidateRasterDimensions(pixelWidth, pixelHeight);

            using var docReader = DocLib.Instance.GetDocReader(
                pdfPath,
                new PageDimensions(targetDpi / 72d));

            using var pageReader = docReader.GetPageReader(pageIndex);
            ValidateRasterDimensions(pageReader.GetPageWidth(), pageReader.GetPageHeight());

            // Docnet умеет сразу grayscale-рендер через RenderFlags.Grayscale,
            // но здесь держим обработку централизованно в image service.
            var rawBytes = pageReader.GetImage(default(RenderFlags));

            return new RasterPageImage
            {
                WidthPixels = pageReader.GetPageWidth(),
                HeightPixels = pageReader.GetPageHeight(),
                PageWidthPoints = pageWidthPoints,
                PageHeightPoints = pageHeightPoints,
                BgraBytes = rawBytes
            };
        }

        /// <summary>Estimates ink coverage and visual complexity from the raster's pixel bytes.</summary>
        /// <param name="bgraBytes">Rendered page pixels in BGRA byte order.</param>
        /// <returns>Estimated ink coverage and visual complexity for the sampled raster.</returns>
        private static (double InkCoverage, double VisualComplexity) AnalyzeRasterBytes(byte[] bgraBytes)
        {
            if (bgraBytes.Length < 4)
                return (0d, 0d);

            int pixelCount = bgraBytes.Length / 4;
            int nonWhitePixels = 0;

            long sumGray = 0;
            long sumGraySq = 0;

            for (int i = 0; i < bgraBytes.Length; i += 4)
            {
                byte b = bgraBytes[i + 0];
                byte g = bgraBytes[i + 1];
                byte r = bgraBytes[i + 2];
                byte a = bgraBytes[i + 3];

                int gray = (r * 299 + g * 587 + b * 114) / 1000;

                // Прозрачные/почти белые считаем фоном
                bool isForeground = a > 16 && gray < 245;
                if (isForeground)
                    nonWhitePixels++;

                sumGray += gray;
                sumGraySq += (long)gray * gray;
            }

            double inkCoverage = pixelCount == 0 ? 0d : (double)nonWhitePixels / pixelCount;

            double mean = (double)sumGray / pixelCount;
            double variance = ((double)sumGraySq / pixelCount) - (mean * mean);

            if (variance < 0)
                variance = 0;

            // Нормируем грубо к диапазону 0..1
            double visualComplexity = Math.Min(1d, Math.Sqrt(variance) / 128d);

            return (inkCoverage, visualComplexity);
        }

        /// <summary>Adds the processed JPEG to a new page at the supplied page dimensions.</summary>
        /// <param name="pdf">Output PDF document awaiting the next page.</param>
        /// <param name="processed">Encoded image and output page dimensions.</param>
        private static void AddJpegPage(SKDocument pdf, ProcessedImageResult processed)
        {
            var canvas = pdf.BeginPage(processed.PageWidthPoints, processed.PageHeightPoints);
            using var image = SKImage.FromEncodedData(processed.JpegBytes)
                ?? throw new InvalidOperationException("Invalid JPEG page image.");
            canvas.DrawImage(image, new SKRect(0, 0, processed.PageWidthPoints, processed.PageHeightPoints),
                new SKSamplingOptions(SKFilterMode.Linear));
            pdf.EndPage();
        }

        /// <summary>Converts PDF points and target resolution into a rounded pixel dimension.</summary>
        /// <param name="points">PDF length measured in points, each one seventy-second of an inch.</param>
        /// <param name="dpi">Target image resolution in dots per inch.</param>
        /// <returns>Rounded pixel length at the specified resolution.</returns>
        private static int PointsToPixels(int points, int dpi)
        {
            var pixels = Math.Round(points / 72d * dpi);
            if (points <= 0 || dpi <= 0 || pixels < 1 || pixels > int.MaxValue)
                throw new InvalidDataException("Invalid PDF raster dimensions.");
            return (int)pixels;
        }

        /// <summary>Rejects nonpositive raster dimensions or a pixel count above the allocated-data limit.</summary>
        /// <param name="width">Requested raster width in pixels.</param>
        /// <param name="height">Requested raster height in pixels.</param>
        private static void ValidateRasterDimensions(int width, int height)
        {
            if (width <= 0 || height <= 0 || (long)width * height > 32L * 1024 * 1024)
                throw new InvalidDataException("PDF page exceeds the raster size limit.");
        }

        /// <summary>Checks that the selected PDF path is present and refers to an existing file.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        private static void ValidateInputFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Path is required.", nameof(path));

            if (!File.Exists(path))
                throw new FileNotFoundException("PDF file not found.", path);
        }

        /// <summary>Checks that the page index is within the zero-based document range.</summary>
        /// <param name="pageIndex">Zero-based index of the requested PDF page.</param>
        /// <param name="pageCount">Number of pages in the document, used as the exclusive upper bound.</param>
        private static void ValidatePageIndex(int pageIndex, int pageCount)
        {
            if (pageIndex < 0 || pageIndex >= pageCount)
                throw new ArgumentOutOfRangeException(nameof(pageIndex), $"Page index must be in range 0..{pageCount - 1}");
        }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.DependencyInjection;
using scp.filestorage.PdfProcessing;
using scp.filestorage.PdfProcessing.Data;
using scp.filestorage.PdfProcessing.Interfaces;
using SkiaSharp;
using Docnet.Core;
using Docnet.Core.Models;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises PDF raster limits, image resizing and encoding, and preservation of physical page size.
/// </summary>
public sealed class PageImageProcessingTests
{
    /// <summary>
    /// Verifies that preflight rejects an oversized PDF raster before invoking native rendering.
    /// </summary>
    [Fact]
    public async Task AnalyzePdf_RejectsOversizedRasterBeforeNativeRendering()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-oversized-page-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            using (var document = SKDocument.CreatePdf(path))
            {
                document.BeginPage(10000, 10000).Clear(SKColors.White);
                document.EndPage();
                document.Close();
            }
            using var services = new ServiceCollection().AddPdfProcessingServices().BuildServiceProvider();
            await Assert.ThrowsAsync<InvalidDataException>(() => services.GetRequiredService<IPdfAnalysisService>()
                .AnalyzeAsync(path, cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies that image processing writes a JPEG constrained by the requested bounds while preserving aspect ratio and physical page size.
    /// </summary>
    /// <param name="grayscale">Whether processing requests grayscale output.</param>
    /// <param name="maxWidth">Maximum output width in pixels.</param>
    /// <param name="maxHeight">Maximum output height in pixels.</param>
    [Theory]
    [InlineData(true, 4, 2)]
    [InlineData(false, 4, 2)]
    [InlineData(true, 40, 20)]
    public async Task Process_ProducesJpegPreservingAspectRatioAndPageSize(bool grayscale, int maxWidth, int maxHeight)
    {
        using var services = new ServiceCollection().AddPdfProcessingServices().BuildServiceProvider();
        var processor = services.GetRequiredService<IPageImageProcessingService>();
        var pixels = new byte[8 * 4 * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 50;
            pixels[offset + 1] = 100;
            pixels[offset + 2] = 200;
            pixels[offset + 3] = 255;
        }

        var result = await processor.ProcessAsync(new RasterPageImage
        {
            WidthPixels = 8, HeightPixels = 4, PageWidthPoints = 600, PageHeightPoints = 300, BgraBytes = pixels
        }, new PdfTransformOptions { ConvertToGrayscale = grayscale, MaxWidth = maxWidth, MaxHeight = maxHeight }, TestContext.Current.CancellationToken);

        Assert.Equal(maxWidth < 8 ? 4 : 8, result.WidthPixels);
        Assert.Equal(maxHeight < 4 ? 2 : 4, result.HeightPixels);
        Assert.Equal(600, result.PageWidthPoints);
        Assert.Equal(300, result.PageHeightPoints);
        Assert.True(result.JpegBytes.Length > 20);
        Assert.Equal(new byte[] { 0xff, 0xd8 }, result.JpegBytes[..2]);
        Assert.Equal(new byte[] { 0xff, 0xd9 }, result.JpegBytes[^2..]);
        using var jpeg = SKBitmap.Decode(result.JpegBytes);
        Assert.Equal(result.WidthPixels, jpeg.Width);
        Assert.Equal(result.HeightPixels, jpeg.Height);
        var pixel = jpeg.GetPixel(0, 0);
        if (grayscale)
        {
            Assert.InRange(Math.Abs(pixel.Red - pixel.Green), 0, 2);
            Assert.InRange(Math.Abs(pixel.Green - pixel.Blue), 0, 2);
        }
        else
        {
            Assert.True(pixel.Red > pixel.Green && pixel.Green > pixel.Blue);
        }
    }

    /// <summary>
    /// Verifies that PDF conversion keeps the physical page dimensions and writes a file that can be opened again.
    /// </summary>
    [Fact]
    public async Task ConvertPdf_PreservesPageSizeAndProducesReadablePdf()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fsc-pdf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var input = Path.Combine(directory, "input.pdf");
        var output = Path.Combine(directory, "output.pdf");
        try
        {
            using (var source = SKDocument.CreatePdf(input))
            {
                var canvas = source.BeginPage(100, 50);
                canvas.Clear(SKColors.Red);
                source.EndPage();
                source.Close();
            }
            using var services = new ServiceCollection().AddPdfProcessingServices().BuildServiceProvider();
            await services.GetRequiredService<IPdfAnalysisService>().ConvertPdfAsync(input, output,
                new PdfTransformOptions { TargetDpi = 72, MaxWidth = 50, ConvertToGrayscale = true }, TestContext.Current.CancellationToken);

            var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            using var reader = DocLib.Instance.GetDocReader(bytes, new PageDimensions(1.0));
            Assert.Equal(1, reader.GetPageCount());
            using var pageReader = reader.GetPageReader(0);
            Assert.Equal(100, pageReader.GetPageWidth());
            Assert.Equal(50, pageReader.GetPageHeight());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

using scp.filestorage.PdfProcessing.Data;
using scp.filestorage.PdfProcessing.Interfaces;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace scp.filestorage.PdfProcessing;

public sealed class RasterPageImageProcessingService : IPageImageProcessingService
{
    public Task<ProcessedImageResult> ProcessAsync(
        RasterPageImage input,
        PdfTransformOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var pixelCount = (long)input.WidthPixels * input.HeightPixels;
        if (input.WidthPixels <= 0 || input.HeightPixels <= 0 || pixelCount > 32L * 1024 * 1024 ||
            input.BgraBytes.LongLength != pixelCount * 4)
            throw new ArgumentException("Invalid or oversized BGRA raster.", nameof(input));
        if (options.JpegQuality is < 1 or > 100 || options.MaxWidth is <= 0 || options.MaxHeight is <= 0)
            throw new ArgumentException("Invalid image transformation limits.", nameof(options));

        var scale = Math.Min(1d, Math.Min(
            options.MaxWidth.HasValue ? (double)options.MaxWidth.Value / input.WidthPixels : 1d,
            options.MaxHeight.HasValue ? (double)options.MaxHeight.Value / input.HeightPixels : 1d));
        var width = Math.Max(1, (int)Math.Round(input.WidthPixels * scale));
        var height = Math.Max(1, (int)Math.Round(input.HeightPixels * scale));

        using var source = new SKBitmap(input.WidthPixels, input.HeightPixels, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        Marshal.Copy(input.BgraBytes, 0, source.GetPixels(), input.BgraBytes.Length);
        using var sourceImage = SKImage.FromBitmap(source);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque))
            ?? throw new InvalidOperationException("Failed to allocate page raster.");
        using var paint = new SKPaint();
        using var grayscale = options.ConvertToGrayscale ? SKColorFilter.CreateColorMatrix(
        [
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0, 0, 0, 1, 0
        ]) : null;
        paint.ColorFilter = grayscale;
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawImage(sourceImage, new SKRect(0, 0, width, height),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        cancellationToken.ThrowIfCancellationRequested();
        using var image = surface.Snapshot();
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, options.JpegQuality)
            ?? throw new InvalidOperationException("Failed to encode page JPEG.");

        return Task.FromResult(new ProcessedImageResult
        {
            JpegBytes = jpeg.ToArray(), WidthPixels = width, HeightPixels = height,
            PageWidthPoints = input.PageWidthPoints, PageHeightPoints = input.PageHeightPoints
        });
    }
}

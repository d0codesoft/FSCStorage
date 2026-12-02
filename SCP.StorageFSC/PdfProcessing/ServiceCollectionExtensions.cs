// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.PdfProcessing.Interfaces;

namespace scp.filestorage.PdfProcessing
{
    /// <summary>Adds the PDF analysis and image-processing services to dependency injection.</summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>Registers the PDF analyzer and raster page processor.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <returns>The service collection with PDF processing registrations added.</returns>
        public static IServiceCollection AddPdfProcessingServices(this IServiceCollection services)
        {
            services.AddSingleton<IPageImageProcessingService, RasterPageImageProcessingService>();
            services.AddSingleton<IPdfAnalysisService, DocnetPdfAnalysisService>();
            return services;
        }
    }
}

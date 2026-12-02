// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Provides synchronous stopping for a hosted service selected by its implementation type.</summary>
    public static class HostedServiceExtension
    {
        /// <summary>Finds and stops the first hosted service of the requested type. Logs a warning if the service is absent.</summary>
        /// <param name="services">Service provider that resolves registered hosted services.</param>
        /// <param name="logger">Logger used when the requested hosted service is absent.</param>
        /// <typeparam name="THostedService">Hosted service implementation to find and stop.</typeparam>
        public static void StopHostedService<THostedService>(IServiceProvider services, ILogger logger)
                where THostedService : class, IHostedService
        {
            var hostedService = services
                .GetServices<IHostedService>()
                .OfType<THostedService>()
                .FirstOrDefault();

            if (hostedService is null)
            {
                logger.LogWarning("Hosted service {HostedServiceType} is not registered.", typeof(THostedService).Name);
                return;
            }

            hostedService.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }
}

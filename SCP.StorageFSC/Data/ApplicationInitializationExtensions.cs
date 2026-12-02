// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Handlers;
using SCP.StorageFSC.InterfacesService;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Connects database initialization and persisted settings publication to application startup.
    /// </summary>
    public static class ApplicationInitializationExtensions
    {
        /// <summary>
        /// Registers the storage-specific Dapper type handlers in the current process.
        /// </summary>
        /// <param name="services">Service collection passed through for startup chaining.</param>
        /// <returns>The original service collection.</returns>
        public static IServiceCollection RegisterDatabase(this IServiceCollection services)
        {
            DapperTypeHandlers.Register();
            return services;
        }

        /// <summary>
        /// Initializes the database structure at application startup.
        /// </summary>
        /// <param name="app">Application whose service provider resolves the database initializer.</param>
        /// <param name="cancellationToken">Token used to cancel database initialization.</param>
        /// <returns>The supplied application after applying migrations and seeding defaults.</returns>
        /// <exception cref="ArgumentNullException">The application is null.</exception>
        public static async Task<WebApplication> InitializeDatabaseAsync(
            this WebApplication app,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(app);

            using var scope = app.Services.CreateScope();

            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
                .CreateLogger("DatabaseInitialization");

            try
            {
                logger.LogInformation("Starting database initialization.");

                var dbInitializer = scope.ServiceProvider.GetRequiredService<IDbInitializer>();
                await dbInitializer.InitializeAsync(cancellationToken);
                await dbInitializer.InitializeDefaultValuesAsync(cancellationToken);

                logger.LogInformation("Database initialization completed successfully.");
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Database initialization failed.");
                throw;
            }

            return app;
        }

        /// <summary>
        /// Resolves the settings service in a temporary scope and applies persisted transfer settings.
        /// </summary>
        /// <param name="app">Application whose service provider resolves the settings service.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The supplied application after its runtime settings load.</returns>
        /// <exception cref="ArgumentNullException">The application is null.</exception>
        public static async Task<WebApplication> LoadSystemSettingsAsync(
            this WebApplication app,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(app);

            using var scope = app.Services.CreateScope();
            var settingsService = scope.ServiceProvider.GetRequiredService<ISystemSettingsService>();
            await settingsService.LoadFileTransferLimiterSettingsAsync(cancellationToken);

            return app;
        }
    }
}

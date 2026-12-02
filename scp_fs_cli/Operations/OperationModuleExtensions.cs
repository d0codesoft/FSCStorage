// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using scp_fs_cli.Services;
using Microsoft.Extensions.DependencyInjection;

namespace scp_fs_cli.Operations
{
    /// <summary>Configures command implementations and builds the registry from dependency injection.</summary>
    public static class OperationModuleExtensions
    {
        /// <summary>Registers the command implementations and services they use.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <returns>The same service collection with CLI registrations added.</returns>
        public static IServiceCollection AddUnitOperations(this IServiceCollection services)
        {
            services.AddSingleton<ClientCliClientFactory>();
            services.AddSingleton<FileUploadService>();

            services.AddSingleton<IUnitOperation, OperationUpload>();
            services.AddSingleton<IUnitOperation, OperationStatus>();

            return services;
        }

        /// <summary>Creates the help and dispatch registry from the registered operations.</summary>
        /// <param name="serviceProvider">Provider containing the registered command instances.</param>
        /// <returns>Registry containing the registered commands.</returns>
        public static ManagerOperation BuildManagerOperation(this IServiceProvider serviceProvider)
        {
            var manager = new ManagerOperation();

            foreach (var operation in serviceProvider.GetServices<IUnitOperation>())
                manager.Register(operation);

            return manager;
        }
    }
}

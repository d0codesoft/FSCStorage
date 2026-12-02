// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace fsc_adm_cli.Operations
{
    /// <summary>Configures command implementations and builds the registry from dependency injection.</summary>
    public static class OperationModuleExtensions
    {
        /// <summary>Registers the command implementations and services they use.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <returns>The same service collection with CLI registrations added.</returns>
        public static IServiceCollection AddUnitOperations(this IServiceCollection services)
        {
            services.AddSingleton<AdminCliClientFactory>();

            services.AddSingleton<IUnitOperation, OperationListAll>();
            services.AddSingleton<IUnitOperation, OperationCreateTenantApi>();
            services.AddSingleton<IUnitOperation, OperationCheckFiles>();
            services.AddSingleton<IUnitOperation, OperationCheckConsistency>();

            return services;
        }

        /// <summary>Creates the help and dispatch registry from the registered operations.</summary>
        /// <param name="serviceProvider">Provider containing the registered command instances.</param>
        /// <returns>Registry containing the registered commands.</returns>
        public static ManagerOperation BuildManagerOperation(this IServiceProvider serviceProvider)
        {
            var manager = new ManagerOperation();
            var operations = serviceProvider.GetServices<IUnitOperation>();

            foreach (var operation in operations)
                manager.Register(operation);

            return manager;
        }
    }
}

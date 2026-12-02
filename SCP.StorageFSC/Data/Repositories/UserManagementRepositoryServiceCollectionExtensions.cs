// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.DependencyInjection;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Registers the scoped repositories used by account administration and authentication.
    /// </summary>
    public static class UserManagementRepositoryServiceCollectionExtensions
    {
        /// <summary>
        /// Registers SQLite repository implementations for accounts, roles, and second-factor state.
        /// </summary>
        /// <param name="services">Service collection receiving the scoped registrations.</param>
        /// <returns>The supplied service collection.</returns>
        /// <exception cref="ArgumentNullException">The service collection is null.</exception>
        public static IServiceCollection AddUserManagementRepositories(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<IUserTwoFactorMethodRepository, UserTwoFactorMethodRepository>();
            services.AddScoped<IUserTwoFactorChallengeRepository, UserTwoFactorChallengeRepository>();
            services.AddScoped<IUserRecoveryCodeRepository, UserRecoveryCodeRepository>();
            services.AddScoped<IUserLoginChallengeRepository, UserLoginChallengeRepository>();
            services.AddScoped<IRoleRepository, RoleRepository>();
            services.AddScoped<IUserRoleRepository, UserRoleRepository>();

            return services;
        }
    }
}

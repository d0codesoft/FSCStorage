// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Security;
using scp.filestorage.Services.Auth;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using System.Text.Encodings.Web;
using System.Text.Json;
using FscStorage.Security;
using System.Text;

namespace SCP.StorageFSC.Security
{
    /// <summary>Initializes bootstrap administrative credentials and stores the generated values in a protected local file.</summary>
    public static class ApplicationAdminBootstrapExtensions
    {
        /// <summary>Name of the protected bootstrap configuration file under the application data root.</summary>
        private const string AdminConfigFileName = "admin.conf";
        /// <summary>The stable system account identifier used during bootstrap.</summary>
        private static readonly Guid SystemUserId = Guid.Parse("019e4feb-8a56-776b-ad21-50a569f12d89");

        /// <summary>Seeds bootstrap access through the service's startup scope and writes any new credential configuration.</summary>
        /// <param name="app">Application whose services or middleware pipeline receive the configuration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The application instance after the bootstrap check finishes.</returns>
        public static async Task<WebApplication> InitializeAdminTokenAsync(
            this WebApplication app,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(app);

            using var scope = app.Services.CreateScope();

            var logger = scope.ServiceProvider
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("AdminBootstrap");

            var userRepository = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var roleRepository = scope.ServiceProvider.GetRequiredService<IRoleRepository>();
            var userRoleRepository = scope.ServiceProvider.GetRequiredService<IUserRoleRepository>();
            var tenantRepository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();
            var apiTokenRepository = scope.ServiceProvider.GetRequiredService<IApiTokenRepository>();
            var passwordHashService = scope.ServiceProvider.GetRequiredService<IPasswordHashService>();

            var baseDirectory = app.Services.GetRequiredService<ApplicationPaths>().BasePath;
            var configPath = Path.Combine(baseDirectory, AdminConfigFileName);
            var legacyConfigPath = Path.Combine(AppContext.BaseDirectory, AdminConfigFileName);
            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(Path.GetFullPath(configPath), Path.GetFullPath(legacyConfigPath), pathComparison) &&
                File.Exists(legacyConfigPath))
            {
                // Retire the old credential file outside the private data directory before continuing.
                RejectSymbolicLink(legacyConfigPath);
                SecretFilePermissions.ProtectFile(legacyConfigPath);
                if (!File.Exists(configPath))
                    File.Move(legacyConfigPath, configPath);
                else
                    throw new InvalidOperationException("Both legacy and storage admin.conf files exist. Remove the retired legacy file before starting.");
            }

            AdminBootstrapConfig config;
            var configChanged = false;

            if (File.Exists(configPath))
            {
                RejectSymbolicLink(configPath);
                SecretFilePermissions.ProtectFile(configPath);
                logger.LogInformation("Admin config file found: {ConfigPath}", configPath);

                var json = await File.ReadAllTextAsync(configPath, cancellationToken);
                config = JsonSerializer.Deserialize<AdminBootstrapConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? throw new InvalidOperationException("Failed to parse admin.conf.");

                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    config.Name = "Administrator";
                    configChanged = true;
                }

                if (string.IsNullOrWhiteSpace(config.Key))
                {
                    config.Key = TokenHashHelper.GenerateToken();
                    configChanged = true;
                }

                if (string.IsNullOrWhiteSpace(config.Password))
                {
                    config.Password = StrongTokenGenerator.GenerateStrong(16, true, true, true, true, "*%$#@");
                    configChanged = true;
                }
            }
            else
            {
                logger.LogWarning("Admin config file not found. Generating new admin credentials.");

                config = new AdminBootstrapConfig
                {
                    Name = "Administrator",
                    Key = TokenHashHelper.GenerateToken(),
                    Password = StrongTokenGenerator.GenerateStrong(16, true, true, true, true,"*%$#@")
                };

                configChanged = true;
            }

            if (configChanged)
            {
                var json = JsonSerializer.Serialize(config, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });

                await WriteAdminConfigAsync(configPath, json, cancellationToken);

                logger.LogWarning("Admin config file saved: {ConfigPath}", configPath);
            }

            var adminUser = await userRepository.GetByIdAsync(
                SystemUserId,
                cancellationToken);

            if (adminUser is null)
            {
                adminUser = new User
                {
                    Id = SystemUserId,
                    Name = config.Name,
                    NormalizedName = Normalize(config.Name),
                    Email = $"{config.Name}@example.com",
                    NormalizedEmail = $"{Normalize(config.Name)}@EXAMPLE.COM",
                    PasswordHash = string.Empty,
                    IsActive = true,
                    TwoFactorEnabled = false,
                    TwoFactorRequiredForEveryLogin = false,
                    PreferredTwoFactorMethod = TwoFactorMethodType.None,
                    CreatedUtc = DateTime.UtcNow
                };

                adminUser.PasswordHash = passwordHashService.HashPassword(
                    adminUser,
                    config.Password);

                var userCreated = await userRepository.InsertAsync(adminUser, cancellationToken);
                if (!userCreated)
                {
                    logger.LogError("Failed to insert administrative user into database.");
                    throw new InvalidOperationException("Failed to create administrative user.");
                }

                logger.LogInformation(
                    "Administrative user created. UserId={UserId}, UserName={UserName}",
                    adminUser.Id,
                    adminUser.Name);
            }
            else
            {
                logger.LogInformation(
                    "Administrative user already exists. UserId={UserId}, UserName={UserName}",
                    adminUser.Id,
                    adminUser.Name);
            }

            var adminRole = await roleRepository.GetByNormalizedNameAsync(
                SystemRoles.AdministratorNormalized,
                cancellationToken);

            if (adminRole is null)
            {
                adminRole = new Role
                {
                    Id = SystemRoles.AdministratorId,
                    Name = SystemRoles.Administrator,
                    NormalizedName = SystemRoles.AdministratorNormalized,
                    Description = "Full system administrator role.",
                    IsSystem = true,
                    CreatedUtc = DateTime.UtcNow
                };

                var roleCreated = await roleRepository.InsertAsync(adminRole, cancellationToken);
                if (!roleCreated)
                {
                    logger.LogError("Failed to insert administrative role into database.");
                    throw new InvalidOperationException("Failed to create administrative role.");
                }

                logger.LogInformation(
                    "Administrative role created. RoleId={RoleId}, RoleName={RoleName}",
                    adminRole.Id,
                    adminRole.Name);
            }

            var adminUserRole = await userRoleRepository.GetByUserIdAndRoleIdAsync(
                adminUser.Id,
                adminRole.Id,
                cancellationToken);

            if (adminUserRole is null)
            {
                adminUserRole = new UserRole
                {
                    UserId = adminUser.Id,
                    RoleId = adminRole.Id,
                    CreatedUtc = DateTime.UtcNow
                };

                var userRoleCreated = await userRoleRepository.InsertAsync(adminUserRole, cancellationToken);
                if (!userRoleCreated)
                {
                    logger.LogError("Failed to assign administrative role to bootstrap user.");
                    throw new InvalidOperationException("Failed to assign administrative role.");
                }

                logger.LogInformation(
                    "Administrative role assigned to user. UserId={UserId}, RoleId={RoleId}",
                    adminUser.Id,
                    adminRole.Id);
            }

            var adminTenant = await tenantRepository.GetByNameAsync(config.Name, cancellationToken);

            if (adminTenant is null)
            {
                adminTenant = new Tenant
                {
                    UserId = adminUser.Id,
                    ExternalTenantId = Guid.NewGuid(),
                    Name = config.Name,
                    IsActive = true,
                    CreatedUtc = DateTime.UtcNow,
                };

                var result = await tenantRepository.InsertAsync(adminTenant, cancellationToken);
                if (!result)
                {
                    logger.LogError("Failed to insert administrative tenant into database.");
                    throw new InvalidOperationException("Failed to create administrative tenant.");
                }

                logger.LogInformation(
                    "Administrative tenant created. TenantId={TenantId}, ExternalTenantId={ExternalTenantId}",
                    adminTenant.Id,
                    adminTenant.ExternalTenantId);
            }
            else if (adminTenant.UserId != adminUser.Id)
            {
                adminTenant.UserId = adminUser.Id;
                adminTenant.MarkUpdated();

                var tenantUpdated = await tenantRepository.UpdateAsync(adminTenant, cancellationToken);
                if (!tenantUpdated)
                {
                    logger.LogError("Failed to update administrative tenant owner user.");
                    throw new InvalidOperationException("Failed to update administrative tenant.");
                }

                logger.LogInformation(
                    "Administrative tenant owner updated. TenantId={TenantId}, UserId={UserId}",
                    adminTenant.Id,
                    adminUser.Id);
            }
            else
            {
                logger.LogInformation(
                    "Administrative tenant already exists. TenantId={TenantId}, TenantGuid={TenantGuid}",
                    adminTenant.Id,
                    adminTenant.ExternalTenantId);
            }

            if (await apiTokenRepository.HasAnyAdminTokenAsync(cancellationToken))
            {
                logger.LogInformation("Administrative API token already exists. Token bootstrap skipped.");
                return app;
            }

            var tokenHash = TokenHashHelper.ComputeSha256(config.Key);

            var existingToken = await apiTokenRepository.GetByHashAsync(tokenHash, cancellationToken);
            if (existingToken is not null)
            {
                logger.LogInformation("Administrative token already exists in database.");
                return app;
            }

            var token = new ApiToken
            {
                UserId = adminUser.Id,
                TenantId = adminTenant.Id,
                Name = "Bootstrap Admin Token",
                TokenHash = tokenHash,
                TokenPrefix = TokenHashHelper.GetPrefix(config.Key),
                IsActive = true,
                CanRead = true,
                CanWrite = true,
                CanDelete = true,
                IsAdmin = true,
                CreatedUtc = DateTime.UtcNow
            };

            _ = await apiTokenRepository.InsertAsync(token, cancellationToken);

            logger.LogInformation(
                "Administrative API token created. TokenId={TokenId}, TenantId={TenantId}, Prefix={TokenPrefix}",
                token.Id,
                adminTenant.Id,
                token.TokenPrefix);

            return app;
        }

        /// <summary>Writes the bootstrap JSON to a protected file.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        /// <param name="json">Optional JSON body to deserialize into the expected model.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        internal static async Task WriteAdminConfigAsync(string path, string json, CancellationToken cancellationToken)
        {
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = SecretFilePermissions.CreateNewFile(temporaryPath))
                await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(json.AsMemory(), cancellationToken);
                    await writer.FlushAsync(cancellationToken);
                }
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        /// <summary>Rejects a reparse point where the bootstrap configuration would be read or written.</summary>
        /// <param name="path">Relative service endpoint used for the HTTP request.</param>
        private static void RejectSymbolicLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Bootstrap credential file must not be a symbolic link.");
        }

        /// <summary>Normalizes configured bootstrap text before comparing or storing it.</summary>
        /// <param name="value">Configuration text or secret to normalize before it is used.</param>
        /// <returns>Normalized account or credential text used during bootstrap.</returns>
        private static string Normalize(string value)
        {
            return value.Trim().ToUpperInvariant();
        }
    }
}

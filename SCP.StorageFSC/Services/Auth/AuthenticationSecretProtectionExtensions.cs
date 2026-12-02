// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.DataProtection;
using SCP.StorageFSC;

namespace scp.filestorage.Services.Auth
{
    /// <summary>Registers dependency injection for protected authentication secrets and configures the key ring.</summary>
    public static class AuthenticationSecretProtectionExtensions
    {
        /// <summary>Configures ASP.NET Core data protection and registers the authentication secret protector.</summary>
        /// <param name="builder">Application builder that provides configuration and service registration.</param>
        /// <param name="applicationPaths">Application paths supplying the fallback Linux key directory.</param>
        /// <returns>The same application builder for chained registration.</returns>
        public static WebApplicationBuilder RegisterAuthenticationSecretProtection(this WebApplicationBuilder builder, ApplicationPaths applicationPaths)
        {
            ArgumentNullException.ThrowIfNull(builder);

            var authSecretProtectionSection =
                builder.Configuration.GetSection("Authentication:SecretProtection");

            builder.Services.Configure<AuthenticationSecretProtectorOptions>(
                authSecretProtectionSection);

            var secretProtectionOptions =
                authSecretProtectionSection.Get<AuthenticationSecretProtectorOptions>()
                ?? new AuthenticationSecretProtectorOptions();

            var dataProtectionBuilder = builder.Services
                .AddDataProtection()
                .SetApplicationName(secretProtectionOptions.ApplicationName);

            if (OperatingSystem.IsLinux())
            {
                var keyDirectory = secretProtectionOptions.LinuxKeyDirectory;

                if (string.IsNullOrWhiteSpace(keyDirectory))
                {
                    keyDirectory = Path.Combine(applicationPaths.BasePath, "DataProtectionKeys");
                }

                // Linux key material is unencrypted on disk; the containing directory must be private.
                const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(keyDirectory, privateDirectory);
                if ((File.GetAttributes(keyDirectory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Data protection key directory must not be a symbolic link.");
                File.SetUnixFileMode(keyDirectory, privateDirectory);
                foreach (var keyFile in Directory.EnumerateFiles(keyDirectory))
                {
                    if ((File.GetAttributes(keyFile) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Data protection keys must not be symbolic links.");
                    File.SetUnixFileMode(keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                dataProtectionBuilder.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
            }

            builder.Services.AddScoped<IAuthenticationSecretProtector, AuthenticationSecretProtector>();

            return builder;
        }
    }
}

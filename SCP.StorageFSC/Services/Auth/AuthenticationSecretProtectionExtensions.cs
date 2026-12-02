using Microsoft.AspNetCore.DataProtection;
using SCP.StorageFSC;

namespace scp.filestorage.Services.Auth
{
    public static class AuthenticationSecretProtectionExtensions
    {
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

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Services;

namespace fsc_adm_cli.Infrastructure
{
    /// <summary>Resolves administrative credentials and constructs an authenticated API client on demand.</summary>
    public sealed class AdminCliClientFactory
    {
        /// <summary>Combines service and login settings with environment overrides and prompts securely for a missing password.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Configured administrative HTTP client owned by the caller.</returns>
        public async Task<FscAdminApiClient> CreateAsync(string[] args, CancellationToken cancellationToken = default)
        {
            var serviceUrl = CliArgReader.GetValue(args, "--service-url")
                ?? Environment.GetEnvironmentVariable("FSC_SERVICE_URL")
                ?? "https://localhost:5771";

            var adminConfPath = ResolveAdminConfPath(CliArgReader.GetValue(args, "--admin-conf"));
            var environmentLogin = Environment.GetEnvironmentVariable("FSC_ADMIN_LOGIN");
            var environmentPassword = Environment.GetEnvironmentVariable("FSC_ADMIN_PASSWORD");
            var adminConf = !File.Exists(adminConfPath) && !string.IsNullOrWhiteSpace(environmentLogin) && !string.IsNullOrWhiteSpace(environmentPassword)
                ? new AdminConfModel(null, null)
                : await AdminConfReader.ReadAsync(adminConfPath, cancellationToken).ConfigureAwait(false);

            var login = environmentLogin ?? adminConf.Name;
            var password = environmentPassword ?? adminConf.Password;
            if (string.IsNullOrWhiteSpace(password))
                password = await SecretConsoleInput.ReadAsync("Admin password: ", cancellationToken).ConfigureAwait(false);

            return new FscAdminApiClient(serviceUrl, adminConf.Key ?? string.Empty, login, password,
                token => SecretConsoleInput.ReadTwoFactorCodeAsync(token),
                CliArgReader.HasFlag(args, "--use-recovery-code"));
        }

        /// <summary>Selects an explicit or environment path before searching standard bootstrap file locations.</summary>
        /// <param name="explicitPath">Explicit file path, or null to use the relevant default search.</param>
        /// <returns>Absolute path of the selected configuration file or the first default candidate.</returns>
        private static string ResolveAdminConfPath(string? explicitPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
                return Path.GetFullPath(explicitPath);

            var envPath = Environment.GetEnvironmentVariable("FSC_ADMIN_CONF");
            if (!string.IsNullOrWhiteSpace(envPath))
                return Path.GetFullPath(envPath);

            var candidates = new[]
            {
                Path.Combine(Environment.CurrentDirectory, "admin.conf"),
                Path.Combine(AppContext.BaseDirectory, "admin.conf"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "bin", "Debug", "net11.0", "admin.conf"))
            };

            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }
    }
}

using fsc_adm_cli.Services;

namespace fsc_adm_cli.Infrastructure
{
    public sealed class AdminCliClientFactory
    {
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

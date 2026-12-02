// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Services;

namespace scp_fs_cli.Infrastructure
{
    /// <summary>Loads file client configuration before constructing a tenant-scoped API client.</summary>
    public sealed class ClientCliClientFactory
    {
        /// <summary>Resolves and reads the selected client configuration file.</summary>
        /// <param name="configPath">Configuration file path, or null to use the executable's default path.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Configured file API client owned by the caller.</returns>
        public async Task<FscFileStorageClient> CreateAsync(string? configPath, CancellationToken cancellationToken = default)
        {
            var resolvedConfigPath = ResolveConfigPath(configPath);
            var config = await ClientConfigReader.ReadAsync(resolvedConfigPath, cancellationToken).ConfigureAwait(false);
            return new FscFileStorageClient(config);
        }

        /// <summary>Resolves the explicit configuration path or selects the file beside the CLI executable.</summary>
        /// <param name="explicitPath">Explicit file path, or null to use the relevant default search.</param>
        /// <returns>Absolute path to the selected client configuration file.</returns>
        private static string ResolveConfigPath(string? explicitPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
                return Path.GetFullPath(explicitPath);

            return Path.Combine(AppContext.BaseDirectory, "client.config");
        }
    }
}

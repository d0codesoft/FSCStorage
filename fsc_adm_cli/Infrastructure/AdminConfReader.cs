// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Infrastructure
{
    /// <summary>Loads the protected bootstrap credential document used by the administrative CLI.</summary>
    public static class AdminConfReader
    {
        /// <summary>Reads and validates the bootstrap credential document before authentication.</summary>
        /// <param name="path">Path to the protected administrative bootstrap configuration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Decoded administrative credentials from the protected file.</returns>
        public static async Task<AdminConfModel> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(path))
                throw new AdminConfException($"admin.conf file was not found: {path}");

            AdminConfModel? model;
            try
            {
                await using var stream = File.OpenRead(path);
                model = await JsonSerializer.DeserializeAsync<AdminConfModel>(
                    stream,
                    JsonOptions.Default,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                throw new AdminConfException($"admin.conf contains invalid JSON: {path}. {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new AdminConfException($"admin.conf could not be read: {path}. {ex.Message}", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new AdminConfException($"admin.conf could not be read because access was denied: {path}. {ex.Message}", ex);
            }

            if (model is null)
                throw new AdminConfException($"admin.conf is invalid: {path}.");

            return model;
        }
    }

    /// <summary>Carries administrative bootstrap credentials read from the local configuration file.</summary>
    /// <param name="Name">Display name associated with the tenant, account or token record.</param>
    /// <param name="Key">The command name used by the dispatcher.</param>
    /// <param name="Password">The password entered for the requested account operation.</param>
    public sealed record AdminConfModel(
        [property: JsonPropertyName("Name")] string? Name,
        [property: JsonPropertyName("Key")] string? Key,
        [property: JsonPropertyName("Password")] string? Password = null);
}

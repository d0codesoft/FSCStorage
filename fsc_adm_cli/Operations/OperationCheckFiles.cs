// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Infrastructure;
using fsc_adm_cli.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;

namespace fsc_adm_cli.Operations
{
    /// <summary>Runs a file round trip with a short-lived tenant token and removes the diagnostic artifact.</summary>
    public sealed class OperationCheckFiles : IUnitOperation
    {
        /// <summary>Gets the command name used by the dispatcher.</summary>
        public string Key => "check-files";

        /// <summary>Gets the command description shown in the help catalog.</summary>
        public string Description => "Verifies file save/list/info/download/delete using a temporary tenant API token.";

        /// <summary>Gets the command usage and supported administrative switches.</summary>
        public string Usage =>
            """
            fsc_adm_cli check-files [options]

            Optional:
              --tenant-id <guid>          Target tenant id. If omitted, current admin tenant is used.
              --category <value>          Category for the test file
              --external-key <value>      Prefix for a unique external key for the test file
              --keep-token                Do not revoke the temporary token after the check
              --service-url <url>         Service base URL
              --admin-conf <path>         Path to admin.conf
            """;

        /// <summary>Checks upload, listing, metadata, download integrity and deletion using a diagnostic token.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Zero when all file verification steps succeed.</returns>
        /// <remarks>Diagnostic cleanup uses an independent short cancellation window after command failure or interruption.</remarks>
        public async Task<int> ExecuteAsync(IServiceProvider services, string[] args, CancellationToken cancellationToken = default)
        {
            var targetTenantId = CliArgReader.GetGuid(args, "--tenant-id");
            var keepToken = CliArgReader.HasFlag(args, "--keep-token");
            var category = CliArgReader.GetValue(args, "--category");
            var keyPrefix = CliArgReader.GetValue(args, "--external-key");
            // Give this check a unique logical key so it cannot replace a tenant file.
            var externalKey = string.IsNullOrWhiteSpace(keyPrefix) ? null : $"{keyPrefix}-{Guid.NewGuid():N}";
            var factory = services.GetRequiredService<AdminCliClientFactory>();
            await using var client = await factory.CreateAsync(args, cancellationToken).ConfigureAwait(false);

            TenantDto targetTenant;

            if (targetTenantId.HasValue)
            {
                targetTenant = await client.GetTenantByIdAsync(targetTenantId.Value, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                targetTenant = await client.GetMyTenantAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Current tenant cannot be resolved from admin token.");
            }

            Console.WriteLine($"Target tenant: {targetTenant.Name} ({targetTenant.Id})");

            var temporaryToken = await client.CreateApiTokenAsync(
                new CreateApiTokenRequest
                {
                    TenantId = targetTenant.Id,
                    Name = $"fsc_adm_cli_check_{DateTime.UtcNow:yyyyMMddHHmmss}",
                    CanRead = true,
                    CanWrite = true,
                    CanDelete = true,
                    IsAdmin = false,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30)
                },
                cancellationToken).ConfigureAwait(false);

            Guid? uploadedFileGuid = null;
            var fileName = $"fsc_check_{DateTime.UtcNow:yyyyMMddHHmmss}.txt";
            var fileBytes = Encoding.UTF8.GetBytes($"fsc_adm_cli check file {DateTime.UtcNow:O}");
            var expectedSha256 = Convert.ToHexString(SHA256.HashData(fileBytes));

            try
            {
                Console.WriteLine("Step 1/5: upload test file...");
                var saveResult = await client.UploadBytesAsync(
                    temporaryToken.PlainTextToken,
                    fileName,
                    fileBytes,
                    category,
                    externalKey,
                    cancellationToken).ConfigureAwait(false);

                if (!saveResult.Success || saveResult.File is null)
                    throw new InvalidOperationException("Upload returned unsuccessful response.");

                uploadedFileGuid = saveResult.File.FileGuid;
                Console.WriteLine($"  Uploaded FileGuid: {uploadedFileGuid}");

                Console.WriteLine("Step 2/5: verify file is visible in list...");
                var files = await client.GetFilesAsync(temporaryToken.PlainTextToken, cancellationToken).ConfigureAwait(false);
                if (!files.Any(x => x.FileGuid == uploadedFileGuid.Value))
                    throw new InvalidOperationException("Uploaded file is not present in tenant file list.");

                Console.WriteLine("Step 3/5: verify file metadata...");
                var fileInfo = await client.GetFileInfoAsync(temporaryToken.PlainTextToken, uploadedFileGuid.Value, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Uploaded file metadata cannot be read.");

                if (!string.Equals(fileInfo.FileName, fileName, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Unexpected file name. Expected '{fileName}', actual '{fileInfo.FileName}'.");

                if (fileInfo.FileSize != fileBytes.Length)
                    throw new InvalidOperationException($"Unexpected file size. Expected {fileBytes.Length}, actual {fileInfo.FileSize}.");

                Console.WriteLine("Step 4/5: verify file download...");
                var downloadedBytes = await client.DownloadFileAsync(temporaryToken.PlainTextToken, uploadedFileGuid.Value, cancellationToken).ConfigureAwait(false);
                var actualSha256 = Convert.ToHexString(SHA256.HashData(downloadedBytes));
                if (!string.Equals(expectedSha256, actualSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Downloaded file hash does not match uploaded content.");

                Console.WriteLine("Step 5/5: delete file and verify removal...");
                await client.DeleteFileAsync(temporaryToken.PlainTextToken, uploadedFileGuid.Value, cancellationToken).ConfigureAwait(false);

                var deletedInfo = await client.TryGetFileInfoAsync(temporaryToken.PlainTextToken, uploadedFileGuid.Value, cancellationToken).ConfigureAwait(false);
                if (deletedInfo is not null)
                    throw new InvalidOperationException("File still exists after delete.");
                uploadedFileGuid = null;

                Console.WriteLine("File check completed successfully.");
                return 0;
            }
            finally
            {
                if (uploadedFileGuid is { } fileGuid)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try
                    {
                        await client.DeleteFileAsync(temporaryToken.PlainTextToken, fileGuid, cleanup.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        Console.Error.WriteLine("Warning: failed to remove the diagnostic file.");
                    }
                }

                if (!keepToken)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try
                    {
                        await client.RevokeApiTokenAsync(temporaryToken.Token.Id, cleanup.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"Warning: failed to revoke temporary token: {ex.Message}");
                    }
                }
                else
                {
                    Console.WriteLine($"Temporary token kept: {temporaryToken.Token.Id}");
                    Console.WriteLine($"PlainTextToken:{Environment.NewLine}{temporaryToken.PlainTextToken}");
                }
            }
        }

    }
}

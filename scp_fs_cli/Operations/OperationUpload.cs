// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using scp_fs_cli.Services;
using Microsoft.Extensions.DependencyInjection;

namespace scp_fs_cli.Operations
{
    /// <summary>Validates upload arguments and delegates the transfer to the file upload coordinator.</summary>
    public sealed class OperationUpload : IUnitOperation
    {
        /// <summary>Gets the command name used by the dispatcher.</summary>
        public string Key => "upload";
        /// <summary>Gets the abbreviated command and argument signature shown in global help.</summary>
        public string UsageSignature => "upload <file>";
        /// <summary>Gets the command description shown in the help catalog.</summary>
        public string Description => "Upload a file to scp.filestorage.";

        /// <summary>Reads a file path and transfer switches before dispatching the upload.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Zero when the transfer succeeds.</returns>
        public async Task<int> ExecuteAsync(IServiceProvider services, string[] args, CancellationToken cancellationToken = default)
        {
            var reader = new CliArgReader(args);
            var threads = reader.ReadInt("--threads", 2);
            var retries = reader.ReadInt("--retries", 3);
            var configPath = reader.ReadOptionalValue("--config");
            var category = reader.ReadOptionalValue("--category");
            var externalKey = reader.ReadOptionalValue("--external-key");
            var filePath = reader.ReadRequiredValue("file");

            if (reader.HasUnconsumedArguments())
                throw new ArgumentException("Unexpected argument. Run upload --help for usage.");

            var uploadService = services.GetRequiredService<FileUploadService>();
            await uploadService.UploadAsync(
                new FileInfo(filePath),
                threads,
                retries,
                configPath,
                category,
                externalKey,
                cancellationToken).ConfigureAwait(false);

            return 0;
        }
    }
}

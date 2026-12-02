// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using scp_fs_cli.Services;

namespace scp_fs_cli.Operations
{
    /// <summary>Displays the current state and recorded parts of a resumable upload.</summary>
    public sealed class OperationStatus : IUnitOperation
    {
        /// <summary>Gets the command name used by the dispatcher.</summary>
        public string Key => "status";
        /// <summary>Gets the abbreviated command and argument signature shown in global help.</summary>
        public string UsageSignature => "status <uploadId>";
        /// <summary>Gets the command description shown in the help catalog.</summary>
        public string Description => "Get multipart upload status by uploadId.";

        /// <summary>Fetches and prints the status of the requested multipart session.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Zero after printing the requested session status.</returns>
        public async Task<int> ExecuteAsync(IServiceProvider services, string[] args, CancellationToken cancellationToken = default)
        {
            var reader = new CliArgReader(args);
            var configPath = reader.ReadOptionalValue("--config");
            var uploadIdRaw = reader.ReadRequiredValue("uploadId");

            if (reader.HasUnconsumedArguments())
                throw new ArgumentException("Unexpected argument. Run status --help for usage.");

            if (!Guid.TryParse(uploadIdRaw, out var uploadId))
                throw new ArgumentException("uploadId must be a valid GUID.");

            var factory = services.GetRequiredService<ClientCliClientFactory>();
            using var client = await factory.CreateAsync(configPath, cancellationToken).ConfigureAwait(false);

            Console.WriteLine($"Service: {client.ServiceUrl}");
            Console.WriteLine($"UploadId: {uploadId}");
            var status = await client.GetMultipartStatusAsync(uploadId, cancellationToken).ConfigureAwait(false);
            Console.WriteLine(status.ToDisplayJson());

            return 0;
        }
    }
}

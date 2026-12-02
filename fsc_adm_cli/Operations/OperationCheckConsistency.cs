// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace fsc_adm_cli.Operations
{
    /// <summary>Queues a database consistency check and displays its task identifier.</summary>
    public sealed class OperationCheckConsistency : IUnitOperation
    {
        /// <summary>Gets the command name used by the dispatcher.</summary>
        public string Key => "check-consistency";

        /// <summary>Gets the command description shown in the help catalog.</summary>
        public string Description => "Queues file storage database consistency check.";

        /// <summary>Gets the command usage and supported administrative switches.</summary>
        public string Usage =>
            """
            fsc_adm_cli check-consistency [options]

            Optional:
              --service-url <url>         Service base URL
              --admin-conf <path>         Path to admin.conf
            """;


        /// <summary>Requests a consistency check and displays the task metadata returned by the server.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Zero when the server accepted the check.</returns>
        public async Task<int> ExecuteAsync(
            IServiceProvider services,
            string[] args,
            CancellationToken cancellationToken = default)
        {
            var factory = services.GetRequiredService<AdminCliClientFactory>();
            await using var client = await factory.CreateAsync(args, cancellationToken).ConfigureAwait(false);

            var task = await client.QueueFileStorageConsistencyCheckAsync(cancellationToken).ConfigureAwait(false);

            Console.WriteLine("File storage consistency check queued.");
            Console.WriteLine($"TaskId: {task.TaskId}");
            Console.WriteLine($"Type: {task.Type}");
            Console.WriteLine($"CreatedAtUtc: {task.CreatedAtUtc:O}");

            return 0;
        }
    }
}

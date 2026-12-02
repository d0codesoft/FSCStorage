// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp_fs_cli.Operations
{
    /// <summary>Defines a selectable CLI command, its help surface and execution contract.</summary>
    public interface IUnitOperation
    {
        /// <summary>Gets the command name used by the dispatcher.</summary>
        string Key { get; }
        /// <summary>Gets the abbreviated command and argument signature shown in global help.</summary>
        string UsageSignature { get; }
        /// <summary>Gets the command description shown in the help catalog.</summary>
        string Description { get; }
        /// <summary>Executes the selected command using its parsed arguments and registered services.</summary>
        /// <param name="services">Dependency injection services registered for the CLI command.</param>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Exit status for the command.</returns>
        Task<int> ExecuteAsync(IServiceProvider services, string[] args, CancellationToken cancellationToken = default);
    }
}

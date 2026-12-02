// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Separates versioned schema installation from initialization of default database records.
    /// </summary>
    public interface IDbInitializer
    {
        /// <summary>
        /// Prepares the database and applies pending schema changes before the application starts using its repositories.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task InitializeAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Seeds built-in roles and ensures managed settings defaults exist after schema installation.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task InitializeDefaultValuesAsync(CancellationToken cancellationToken = default);
    }
}

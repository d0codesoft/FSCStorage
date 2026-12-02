// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Adds repository operation context to a provider or data mapping failure.
    /// </summary>
    public sealed class RepositoryException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the repository exception.
        /// </summary>
        /// <param name="message">Explanation identifying the failed repository operation.</param>
        /// <param name="innerException">Underlying failure that caused the operation to fail.</param>
        public RepositoryException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}

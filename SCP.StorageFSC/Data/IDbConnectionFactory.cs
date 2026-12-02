// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Data;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Creates provider connections for repository commands and startup migrations.
    /// </summary>
    public interface IDbConnectionFactory
    {
        /// <summary>
        /// Creates a database connection for the calling operation.
        /// </summary>
        /// <returns>A caller-owned database connection.</returns>
        IDbConnection CreateConnection();
    }
}

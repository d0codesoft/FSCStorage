// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;

namespace scp.filestorage.Data.Handlers
{
    /// <summary>
    /// Registers the binary GUID and round-trip UTC timestamp mappings used by storage repositories.
    /// </summary>
    public static class DapperTypeHandlers
    {
        /// <summary>
        /// Interlocked flag that prevents reapplying the process-wide Dapper mappings.
        /// </summary>
        private static int _registered;

        /// <summary>
        /// Registers the storage type handlers once, replacing default GUID mapping and clearing cached query mappings.
        /// </summary>
        public static void Register()
        {
            if (Interlocked.Exchange(ref _registered, 1) == 1)
                return;

            SqlMapper.RemoveTypeMap(typeof(Guid));
            SqlMapper.RemoveTypeMap(typeof(Guid?));

            SqlMapper.AddTypeHandler<Guid>(new GuidV7BinaryTypeHandler());
            SqlMapper.AddTypeHandler<Guid?>(new NullableGuidV7BinaryTypeHandler());
            SqlMapper.AddTypeHandler<DateTime>(new UtcDateTimeHandler());
            SqlMapper.AddTypeHandler<DateTime?>(new NullableUtcDateTimeHandler());
            SqlMapper.PurgeQueryCache();
        }
    }
}

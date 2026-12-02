// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using System.Data;

namespace scp.filestorage.Data.Handlers
{
    /// <summary>
    /// Maps nullable GUIDs to 16-byte big-endian SQLite BLOBs.
    /// </summary>
    public sealed class NullableGuidV7BinaryTypeHandler : SqlMapper.TypeHandler<Guid?>
    {
        /// <summary>
        /// Binds a GUID as a binary parameter using its big-endian bytes.
        /// </summary>
        /// <param name="parameter">Database parameter that receives the converted value.</param>
        /// <param name="value">GUID to store, or null to bind SQL NULL.</param>
        public override void SetValue(IDbDataParameter parameter, Guid? value)
        {
            parameter.DbType = DbType.Binary;
            parameter.Size = 16;
            parameter.Value = value.HasValue
                ? value.Value.ToByteArray(bigEndian: true)
                : DBNull.Value;
        }

        /// <summary>
        /// Reads a GUID from binary data, a provider GUID, or parseable legacy text.
        /// </summary>
        /// <param name="value">Provider GUID, 16-byte binary value, valid GUID text, or SQL NULL.</param>
        /// <returns>The decoded GUID, or null for a missing value.</returns>
        /// <exception cref="DataException">The provider value cannot be interpreted as a GUID.</exception>
        public override Guid? Parse(object value)
        {
            return value switch
            {
                null or DBNull => null,

                Guid guid => guid,

                byte[] bytes when bytes.Length == 16
                    => new Guid(bytes, bigEndian: true),

                ReadOnlyMemory<byte> memory when memory.Length == 16
                    => new Guid(memory.Span, bigEndian: true),

                string text when Guid.TryParse(text, out var guid)
                    => guid,

                _ => throw new DataException(
                    $"Cannot convert value of type '{value.GetType().FullName}' to nullable Guid.")
            };
        }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using System.Data;

namespace scp.filestorage.Data.Handlers
{
    /// <summary>
    /// Maps database timestamps to UTC date and time values.
    /// </summary>
    public sealed class UtcDateTimeHandler : SqlMapper.TypeHandler<DateTime>
    {
        /// <summary>
        /// Converts the timestamp to UTC and binds its round-trip string representation.
        /// </summary>
        /// <param name="parameter">Database parameter that receives the converted value.</param>
        /// <param name="value">Timestamp to store.</param>
        public override void SetValue(IDbDataParameter parameter, DateTime value)
        {
            parameter.Value = value.ToUniversalTime()
                .ToString("O"); // ISO8601
        }

        /// <summary>
        /// Reads a provider timestamp as UTC and interprets unspecified textual timestamps as UTC.
        /// </summary>
        /// <param name="value">Provider value convertible to a date and time.</param>
        /// <returns>The timestamp with UTC kind.</returns>
        public override DateTime Parse(object value)
        {
            if (value is string s)
            {
                var parsed = DateTime.Parse(
                    s,
                    null,
                    System.Globalization.DateTimeStyles.RoundtripKind);

                return parsed.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
                    : parsed.ToUniversalTime();
            }

            return DateTime.SpecifyKind(
                Convert.ToDateTime(value),
                DateTimeKind.Utc);
        }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp_fs_cli.Infrastructure
{
    /// <summary>Formats byte counts for the command-line display.</summary>
    public static class SizeFormatter
    {
        /// <summary>Selects a readable binary size unit for a byte count.</summary>
        /// <param name="bytes">File bytes to upload or byte count to format, according to the operation.</param>
        /// <returns>Human-readable size string in the selected binary unit.</returns>
        public static string Format(long bytes)
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            double value = bytes;
            var unitIndex = 0;

            while (value >= 1024 && unitIndex < units.Length - 1)
            {
                value /= 1024;
                unitIndex++;
            }

            return $"{value:0.##} {units[unitIndex]}";
        }
    }
}

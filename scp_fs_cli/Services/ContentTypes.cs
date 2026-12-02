// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp_fs_cli.Services
{
    /// <summary>Resolves file media types for upload requests.</summary>
    public static class ContentTypes
    {
        /// <summary>Selects a media type from a recognized extension with a binary fallback.</summary>
        /// <param name="extension">File extension used to select the media type.</param>
        /// <returns>Media type for the given extension or the binary fallback.</returns>
        public static string Get(string extension)
        {
            return extension.ToLowerInvariant() switch
            {
                ".txt" => "text/plain",
                ".json" => "application/json",
                ".pdf" => "application/pdf",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".zip" => "application/zip",
                ".xml" => "application/xml",
                _ => "application/octet-stream"
            };
        }
    }
}

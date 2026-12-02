// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Common;

/// <summary>Defines file, part-count and multipart request limits used by upload admission.</summary>
public static class FileUploadLimits
{
    // Larger files use the bounded streaming multipart upload API.
    /// <summary>The maximum supported byte size of a standard single-file upload.</summary>
    public const long SingleFileBytes = 128L * 1024 * 1024;
    /// <summary>The maximum number of parts registered for one session.</summary>
    public const int MaximumMultipartParts = 10_000;
    /// <summary>Allowed multipart envelope size for a standard upload, including form overhead.</summary>
    public const long FormRequestBytes = SingleFileBytes + 1024 * 1024;
}

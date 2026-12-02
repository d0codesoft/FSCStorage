// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto;

/// <summary>
/// Advertises the currently accepted limits for single-file and multipart uploads.
/// </summary>
/// <param name="MinPartSizeBytes">Minimum nominal part size in bytes.</param>
/// <param name="MaxPartSizeBytes">Maximum nominal part size in bytes.</param>
/// <param name="MaxParts">Maximum number of parts in one upload.</param>
/// <param name="MaxSingleFileBytes">Maximum number of bytes in a single-file upload.</param>
public sealed record MultipartCapabilitiesDto(long MinPartSizeBytes, long MaxPartSizeBytes, int MaxParts, long MaxSingleFileBytes);

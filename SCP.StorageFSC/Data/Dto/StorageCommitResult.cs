// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Dto;

/// <summary>
/// Reports the backing object and optional tenant link after a storage commit.
/// </summary>
/// <param name="StoredFile">Persisted backing object for the committed bytes.</param>
/// <param name="TenantFile">Persisted tenant link, or null if the object was registered without one.</param>
/// <param name="Deduplicated">Whether the commit reused registered content.</param>
public sealed record StorageCommitResult(StoredFile StoredFile, TenantFile? TenantFile, bool Deduplicated);

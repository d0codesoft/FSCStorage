// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories;

/// <summary>
/// Captures the configuration revision and settings values read together from storage.
/// </summary>
/// <param name="Revision">Persisted revision at the time of the snapshot.</param>
/// <param name="Settings">Settings retrieved alongside the revision.</param>
public sealed record SystemSettingsSnapshot(long Revision, IReadOnlyList<SystemSetting> Settings);

/// <summary>
/// Reports that the expected revision could not be advanced when saving managed settings.
/// </summary>
public sealed class SettingsRevisionConflictException : Exception
{
    /// <summary>
    /// Initializes a new instance of the settings revision conflict exception with a message requesting a reload.
    /// </summary>
    public SettingsRevisionConflictException() : base("Settings changed since they were loaded. Load the current revision before saving.") { }
}

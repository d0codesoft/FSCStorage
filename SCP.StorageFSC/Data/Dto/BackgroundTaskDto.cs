// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Exposes the status of background storage work and the timestamps of its execution stages.
    /// </summary>
    /// <param name="TaskId">Identifier of the background operation.</param>
    /// <param name="Type">Numeric discriminator for the kind of operation.</param>
    /// <param name="TypeName">Display name for the kind of operation.</param>
    /// <param name="Status">Current execution state of the background task.</param>
    /// <param name="StatusName">Display name of the execution state.</param>
    /// <param name="TenantId">Owning tenant identifier, or null for work without a tenant.</param>
    /// <param name="Descr">Human-readable task description.</param>
    /// <param name="ValueId">Identifier of the affected upload or file, or null when inapplicable.</param>
    /// <param name="QueuedAtUtc">UTC time when the task was queued.</param>
    /// <param name="StartedAtUtc">UTC time when execution started, if it has started.</param>
    /// <param name="CompletedAtUtc">UTC time when execution completed, if it completed.</param>
    /// <param name="FailedAtUtc">UTC time when execution failed, if it failed.</param>
    /// <param name="ErrorMessage">Failure explanation, when recorded.</param>
    /// <param name="ResultSummary">Brief description of the operation's result, when available.</param>
    public sealed record BackgroundTaskDto(
        Guid TaskId,
        short Type,
        string TypeName,
        BackgroundTaskStatus Status,
        string StatusName,
        Guid? TenantId,
        string Descr,
        Guid? ValueId,
        DateTime QueuedAtUtc,
        DateTime? StartedAtUtc,
        DateTime? CompletedAtUtc,
        DateTime? FailedAtUtc,
        string? ErrorMessage,
        string? ResultSummary);
}

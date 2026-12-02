// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.webui.Models
{
    /// <summary>Represents the storage worker task and its progress for administrative monitoring.</summary>
    public sealed class BackgroundTaskViewModel
    {
        /// <summary>Gets or sets the durable identifier assigned to the background task.</summary>
        public Guid TaskId { get; set; }
        /// <summary>Gets or sets the numeric kind of work scheduled in the storage worker.</summary>
        public short Type { get; set; }
        /// <summary>Gets or sets the display label for the task's operation kind.</summary>
        public string TypeName { get; set; } = string.Empty;
        /// <summary>Gets or sets the numeric lifecycle state of the task.</summary>
        public int Status { get; set; }
        /// <summary>Gets or sets the display label for the task's current lifecycle state.</summary>
        public string StatusName { get; set; } = string.Empty;
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid? TenantId { get; set; }
        /// <summary>Gets or sets the description displayed for the queued operation.</summary>
        public string Descr { get; set; } = string.Empty;
        /// <summary>Gets or sets the identifier of the resource processed by the task, when supplied.</summary>
        public Guid? ValueId { get; set; }
        /// <summary>Gets or sets the UTC time when the background task entered the queue.</summary>
        public DateTime QueuedAtUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the worker started the task, if started.</summary>
        public DateTime? StartedAtUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the task completed, if available.</summary>
        public DateTime? CompletedAtUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the task failed, if available.</summary>
        public DateTime? FailedAtUtc { get; set; }
        /// <summary>Gets or sets the service's explanation for an unsuccessful operation, when available.</summary>
        public string? ErrorMessage { get; set; }
        /// <summary>Gets or sets the outcome summary returned by the worker, if recorded.</summary>
        public string? ResultSummary { get; set; }
    }
}

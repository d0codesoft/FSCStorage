// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// Provides identity and change tracking metadata for persisted entities.
    /// </summary>
    public abstract class EntityBase
    {
        /// <summary>
        /// Gets or initializes the persistent identity, which defaults to a version 7 GUID.
        /// </summary>
        public Guid Id { get; init; } = Guid.CreateVersion7();
        /// <summary>
        /// Gets or initializes the UTC creation time.
        /// </summary>
        public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
        /// <summary>
        /// Gets the UTC time of the last recorded update, or null before the first update.
        /// </summary>
        public DateTime? UpdatedUtc { get; private set; }
        /// <summary>
        /// Gets the change token regenerated whenever the entity is marked as updated.
        /// </summary>
        public Guid RowVersion { get; private set; } = Guid.NewGuid();

        /// <summary>
        /// Stamps the entity with the current UTC time and generates a new change token.
        /// </summary>
        public void MarkUpdated()
        {
            UpdatedUtc = DateTime.UtcNow;
            RowVersion = Guid.NewGuid();
        }
    }
}
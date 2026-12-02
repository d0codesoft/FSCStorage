// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Classifies the outcome returned to callers when a file is saved.
    /// </summary>
    public enum SaveFileStatus
    {
        /// <summary>
        /// The operation saved the file successfully.
        /// </summary>
        Success = 0,
        /// <summary>
        /// The provided metadata or bytes failed validation.
        /// </summary>
        ValidationError = 1,
        /// <summary>
        /// The caller lacks write access or the selected tenant is unavailable.
        /// </summary>
        AccessDenied = 2,
        /// <summary>
        /// The file could not be committed to storage.
        /// </summary>
        StorageFailed = 3,
        /// <summary>
        /// The persistence step failed.
        /// </summary>
        DatabaseFailed = 4,
        /// <summary>
        /// The supplied file key conflicts with an existing association.
        /// </summary>
        DuplicateFile = 5,
        /// <summary>
        /// An existing file association satisfied the request.
        /// </summary>
        AlreadyExists = 6
    }
}

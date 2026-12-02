// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Reports the outcome of saving a file and carries file metadata on success.
    /// </summary>
    public sealed class SaveFileResult
    {
        /// <summary>
        /// Gets or initializes whether the save operation succeeded.
        /// </summary>
        public bool Success { get; init; }
        /// <summary>
        /// Gets or initializes the outcome classification used by callers to interpret the result.
        /// </summary>
        public SaveFileStatus Status { get; init; }
        /// <summary>
        /// Gets or initializes the machine-readable failure code, or null when no error is present.
        /// </summary>
        public string? ErrorCode { get; init; }
        /// <summary>
        /// Gets or initializes the explanatory failure message, or null when no error is present.
        /// </summary>
        public string? ErrorMessage { get; init; }
        /// <summary>
        /// Gets or initializes the resulting tenant file on success, or null on failure.
        /// </summary>
        public StoredTenantFileDto? File { get; init; }
        /// <summary>
        /// Gets or initializes whether the save reused an existing stored object.
        /// </summary>
        public bool IsDeduplicated { get; init; }
        /// <summary>
        /// Gets or initializes whether the tenant already had the file association.
        /// </summary>
        public bool AlreadyExistsForTenant { get; init; }

        /// <summary>
        /// Creates a successful save result with metadata and storage reuse flags.
        /// </summary>
        /// <param name="file">Metadata for the saved tenant file.</param>
        /// <param name="isDeduplicated">Whether the save reused a stored object.</param>
        /// <param name="alreadyExistsForTenant">Whether the tenant already had the file association.</param>
        /// <param name="status">Outcome classification, defaulting to success.</param>
        /// <returns>A successful result containing the supplied file metadata.</returns>
        public static SaveFileResult Ok(
            StoredTenantFileDto file,
            bool isDeduplicated = false,
            bool alreadyExistsForTenant = false,
            SaveFileStatus status = SaveFileStatus.Success)
        {
            return new SaveFileResult
            {
                Success = true,
                Status = status,
                File = file,
                IsDeduplicated = isDeduplicated,
                AlreadyExistsForTenant = alreadyExistsForTenant
            };
        }

        /// <summary>
        /// Creates a failed save result carrying an error code and explanation.
        /// </summary>
        /// <param name="status">Outcome classification for the failure.</param>
        /// <param name="errorCode">Machine-readable failure code.</param>
        /// <param name="errorMessage">Client-facing explanation of the failure.</param>
        /// <returns>A failed result containing the supplied error information.</returns>
        public static SaveFileResult Fail(
            SaveFileStatus status,
            string errorCode,
            string errorMessage)
        {
            return new SaveFileResult
            {
                Success = false,
                Status = status,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage
            };
        }
    }
}

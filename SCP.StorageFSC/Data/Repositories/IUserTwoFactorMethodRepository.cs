// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists second-factor enrollment and applies guarded usage and configuration changes.
    /// </summary>
    public interface IUserTwoFactorMethodRepository
    {
        /// <summary>
        /// Persists a second-factor enrollment and its verification state.
        /// </summary>
        /// <param name="method">Enrollment containing the settings and security state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the enrollment row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an enrollment by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching enrollment, or null when absent.</returns>
        Task<UserTwoFactorMethod?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists second-factor enrollments associated with an account.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The enrolled methods with defaults first and then by method type.</returns>
        Task<IReadOnlyList<UserTwoFactorMethod>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an account's default enrollment among enabled and confirmed methods.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching default enrollment, or null when none qualifies.</returns>
        Task<UserTwoFactorMethod?> GetDefaultAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds the account's enrollment for the specified factor type.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="methodType">Authentication factor mechanism to match.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching enrollment, or null when absent.</returns>
        Task<UserTwoFactorMethod?> GetByUserAndTypeAsync(Guid userId, TwoFactorMethodType methodType, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates the stored configuration and state of an existing enrollment.
        /// </summary>
        /// <param name="method">Enrollment containing the settings and security state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the enrollment row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically records an authenticator step newer than the one stored when the enrolled secret still matches and the method is available.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="secretEncrypted">Expected encrypted enrollment secret read during code verification.</param>
        /// <param name="timeStep">Validated authenticator time step to record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the step was consumed. Otherwise, false.</returns>
        Task<bool> TryUseTimeStepAsync(Guid id, string secretEncrypted, long timeStep, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records a failure on an eligible enrollment and applies a 15-minute lock when its failure count reaches five.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the enrollment met the availability guards and was updated. Otherwise, false.</returns>
        Task<bool> RecordFailedAttemptAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically enables account two-factor authentication and confirms the unchanged authenticator enrollment.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="methodId">Internal identifier of the authenticator enrollment.</param>
        /// <param name="methodRowVersion">Expected enrollment change token read during verification.</param>
        /// <param name="timeStep">Validated authenticator time step to record.</param>
        /// <param name="newSecurityStamp">Replacement stamp used to invalidate previously issued authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if both guarded updates committed. Otherwise, false.</returns>
        Task<bool> TryConfirmAuthenticatorAsync(Guid userId, string securityStamp, Guid methodId, Guid methodRowVersion, long timeStep, string newSecurityStamp, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically disables account two-factor authentication and disables the associated enrolled methods.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="newSecurityStamp">Replacement stamp used to invalidate previously issued authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the guarded account change and corresponding method changes committed. Otherwise, false.</returns>
        Task<bool> TryDisableForUserAsync(Guid userId, string securityStamp, string newSecurityStamp, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes an enrolled factor by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an enrollment row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Services.Auth;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Records user authentication outcomes and exposes a paged view of those events.
    /// </summary>
    public interface IUserAuthenticationAuditService
    {
        /// <summary>
        /// Records the outcome of a password sign-in attempt.
        /// </summary>
        /// <param name="context">HTTP request associated with the attempt.</param>
        /// <param name="login">User name or email supplied as the sign-in identifier.</param>
        /// <param name="result">Authentication result used to populate the audit event.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LogPasswordLoginAsync(
            HttpContext context,
            string login,
            LoginResult result,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Records the outcome of a second-factor verification attempt.
        /// </summary>
        /// <param name="context">HTTP request associated with the attempt.</param>
        /// <param name="result">Verification outcome used to populate the audit event.</param>
        /// <param name="eventType">Audit category describing the second-factor operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LogTwoFactorAsync(
            HttpContext context,
            VerifyTwoFactorResult result,
            string eventType,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads authentication notifications with optional user filtering.
        /// </summary>
        /// <param name="userId">User to filter by, or null to include events for all users.</param>
        /// <param name="pageNumber">One-based page number, clamped to at least one.</param>
        /// <param name="pageSize">Requested events per page, clamped to a range from 1 through 200.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The requested page with effective paging values and the total number of matching events.</returns>
        Task<UserAuthenticationNotificationPageDto> GetNotificationsAsync(
            Guid? userId = null,
            int pageNumber = 1,
            int pageSize = 20,
            CancellationToken cancellationToken = default);
    }
}

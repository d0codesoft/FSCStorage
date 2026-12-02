// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services.TwoFactor
{
    /// <summary>
    /// Sends email messages.
    /// </summary>
    public interface IEmailSender
    {
        /// <summary>
        /// Sends an email message.
        /// </summary>
        /// <param name="to">Recipient email address.</param>
        /// <param name="subject">Subject of the email.</param>
        /// <param name="body">Message body to send.</param>
        /// <param name="cancellationToken">Token used to cancel delivery.</param>
        Task SendAsync(
            string to,
            string subject,
            string body,
            CancellationToken cancellationToken = default);
    }
}

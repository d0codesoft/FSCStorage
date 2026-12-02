// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Mail;

namespace scp.filestorage.Services.TwoFactor
{
    /// <summary>
    /// Sends email messages using SMTP.
    /// </summary>
    public sealed class SmtpEmailSender : IEmailSender
    {
        /// <summary>SMTP server, TLS, sender, and credential settings used when sending email.</summary>
        private readonly SmtpEmailSenderOptions _options;

        /// <summary>Initializes the SMTP sender with the configured transport options.</summary>
        /// <param name="options">SMTP options including the required TLS configuration.</param>
        public SmtpEmailSender(IOptions<SmtpEmailSenderOptions> options)
        {
            _options = options.Value;
        }

        /// <summary>Sends a plain-text verification email through the configured TLS-enabled SMTP server.</summary>
        /// <param name="to">Recipient email address.</param>
        /// <param name="subject">Nonempty email subject.</param>
        /// <param name="body">Plain-text email body.</param>
        /// <param name="cancellationToken">Token used to cancel SMTP delivery.</param>
        public async Task SendAsync(
            string to,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(to))
                throw new ArgumentException("Recipient email address cannot be empty.", nameof(to));

            if (string.IsNullOrWhiteSpace(subject))
                throw new ArgumentException("Email subject cannot be empty.", nameof(subject));

            if (string.IsNullOrWhiteSpace(_options.Host))
                throw new InvalidOperationException("SMTP host is not configured.");

            if (!_options.EnableSsl)
                throw new InvalidOperationException("SMTP TLS is required when sending verification codes.");

            using var message = new MailMessage
            {
                From = new MailAddress(_options.FromAddress, _options.FromName),
                Subject = subject,
                Body = body,
                IsBodyHtml = false
            };

            message.To.Add(to);

            using var client = new SmtpClient(_options.Host, _options.Port)
            {
                EnableSsl = _options.EnableSsl
            };

            if (!string.IsNullOrWhiteSpace(_options.UserName))
            {
                client.Credentials = new NetworkCredential(
                    _options.UserName,
                    _options.Password);
            }

            await client.SendMailAsync(message, cancellationToken);
        }
    }
}

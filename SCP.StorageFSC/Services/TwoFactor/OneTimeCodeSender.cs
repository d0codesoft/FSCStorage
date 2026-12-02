// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Options;
using scp.filestorage.Services.Auth;

namespace scp.filestorage.Services.TwoFactor
{
    /// <summary>
    /// Sends one-time authentication codes using email or SMS.
    /// </summary>
    public sealed class OneTimeCodeSender : IOneTimeCodeSender
    {
        /// <summary>Email transport used to deliver one-time codes.</summary>
        private readonly IEmailSender _emailSender;
        /// <summary>Configured email subject, code lifetime, and SMS feature flag.</summary>
        private readonly OneTimeCodeOptions _options;
        /// <summary>Logger for delivery diagnostics with masked destinations.</summary>
        private readonly ILogger<OneTimeCodeSender> _logger;

        /// <summary>Initializes one-time code delivery with the selected email transport and settings.</summary>
        /// <param name="emailSender">Email transport for delivering codes.</param>
        /// <param name="options">Code delivery and lifetime options.</param>
        /// <param name="logger">Logger for masked delivery diagnostics.</param>
        public OneTimeCodeSender(
            IEmailSender emailSender,
            IOptions<OneTimeCodeOptions> options,
            ILogger<OneTimeCodeSender> logger)
        {
            _emailSender = emailSender;
            _options = options.Value;
            _logger = logger;
        }

        /// <summary>Sends a one-time code by email with its advertised validity window.</summary>
        /// <param name="email">Recipient email address, which must be nonempty.</param>
        /// <param name="code">One-time verification code included in the message.</param>
        /// <param name="cancellationToken">Token used to cancel sending the email.</param>
        public async Task SendEmailCodeAsync(
            string email,
            string code,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(email))
                throw new ArgumentException("Email address cannot be empty.", nameof(email));

            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("Verification code cannot be empty.", nameof(code));

            var body = CreateEmailBody(code);

            await _emailSender.SendAsync(
                email,
                _options.EmailSubject,
                body,
                cancellationToken);

            _logger.LogInformation(
                "One-time authentication code was sent by email to {MaskedEmail}.",
                MaskEmail(email));
        }

        /// <summary>Validates an SMS delivery attempt and prepares the message. This implementation has no active SMS transport.</summary>
        /// <param name="phoneNumber">Recipient phone number, which must be nonempty.</param>
        /// <param name="code">One-time verification code to include in the prepared message.</param>
        /// <param name="cancellationToken">Caller cancellation token reserved for the SMS transport.</param>
        public async Task SendSmsCodeAsync(
            string phoneNumber,
            string code,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber))
                throw new ArgumentException("Phone number cannot be empty.", nameof(phoneNumber));

            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("Verification code cannot be empty.", nameof(code));

            if (!_options.SmsEnabled)
                throw new InvalidOperationException("SMS delivery is disabled.");

            var message = CreateSmsMessage(code);

            //await _smsSender.SendAsync(
            //    phoneNumber,
            //    message,
            //    cancellationToken);

            _logger.LogInformation(
                "One-time authentication code was sent by SMS to {MaskedPhoneNumber}.",
                MaskPhoneNumber(phoneNumber));
        }

        /// <summary>Formats a plain-text verification email with the code's configured lifetime.</summary>
        /// <param name="code">One-time verification code to embed.</param>
        /// <returns>Body of the verification email.</returns>
        private string CreateEmailBody(string code)
        {
            return $"""
                Your FSCStorage verification code is:

                {code}

                This code is valid for {_options.CodeLifetimeMinutes} minutes.

                If you did not request this code, ignore this message.
                """;
        }

        /// <summary>Formats the compact SMS text with the code's configured lifetime.</summary>
        /// <param name="code">One-time verification code to embed.</param>
        /// <returns>Prepared verification SMS text.</returns>
        private string CreateSmsMessage(string code)
        {
            return $"FSCStorage verification code: {code}. Valid for {_options.CodeLifetimeMinutes} minutes.";
        }

        /// <summary>Obscures an email local part before logging it.</summary>
        /// <param name="email">Email address to mask.</param>
        /// <returns>Masked address with the domain retained when the address can be split.</returns>
        private static string MaskEmail(string email)
        {
            var atIndex = email.IndexOf('@', StringComparison.Ordinal);

            if (atIndex <= 1)
                return "***";

            var name = email[..atIndex];
            var domain = email[(atIndex + 1)..];

            var visibleName = name.Length <= 2
                ? name[0].ToString()
                : name[..2];

            return $"{visibleName}***@{domain}";
        }

        /// <summary>Obscures a phone number before logging it.</summary>
        /// <param name="phoneNumber">Phone number to mask.</param>
        /// <returns>Masked digits with at most the final four digits visible.</returns>
        private static string MaskPhoneNumber(string phoneNumber)
        {
            var digits = new string(phoneNumber.Where(char.IsDigit).ToArray());

            if (digits.Length <= 4)
                return "***";

            return $"***{digits[^4..]}";
        }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Options;
using scp.filestorage.Services.TwoFactor;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises the requirement for TLS before attempting SMTP delivery.
/// </summary>
public sealed class SmtpTransportSecurityTests
{
    /// <summary>
    /// Verifies that mail delivery rejects disabled TLS before opening an SMTP connection.
    /// </summary>
    [Fact]
    public async Task SendAsync_WhenTlsDisabled_RejectsBeforeConnecting()
    {
        var sender = new SmtpEmailSender(Options.Create(new SmtpEmailSenderOptions
        {
            Host = "127.0.0.1",
            Port = 1,
            EnableSsl = false,
            FromAddress = "sender@example.com"
        }));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendAsync(
            "recipient@example.com", "Verification code", "123456", TestContext.Current.CancellationToken));

        Assert.Contains("TLS", error.Message);
    }
}

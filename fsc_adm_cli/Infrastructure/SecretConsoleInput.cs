// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text;

namespace fsc_adm_cli.Infrastructure;

/// <summary>Reads administrative secrets from protected input without echoing them.</summary>
internal static class SecretConsoleInput
{
    /// <summary>Reads the configured verification code or prompts in an interactive terminal.</summary>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The configured or interactively entered code.</returns>
    public static Task<string> ReadTwoFactorCodeAsync(CancellationToken cancellationToken)
    {
        var configured = Environment.GetEnvironmentVariable("FSC_ADMIN_TWO_FACTOR_CODE");
        return string.IsNullOrWhiteSpace(configured)
            ? ReadAsync("Verification or recovery code: ", cancellationToken)
            : Task.FromResult(configured);
    }

    /// <summary>Collects a secret from an interactive console without displaying its characters.</summary>
    /// <param name="prompt">Text displayed on standard error before collecting the secret.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The entered secret after the user confirms input.</returns>
    public static async Task<string> ReadAsync(string prompt, CancellationToken cancellationToken)
    {
        if (Console.IsInputRedirected)
            throw new InvalidOperationException("Interactive secret input is unavailable. Use the protected admin configuration or FSC_ADMIN_PASSWORD / FSC_ADMIN_TWO_FACTOR_CODE.");

        Console.Error.Write(prompt);
        var value = new StringBuilder();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return value.ToString();
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length > 0)
                        value.Length--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    value.Append(key.KeyChar);
                }
            }
        }
        finally
        {
            value.Clear();
            Console.Error.WriteLine();
        }
    }
}

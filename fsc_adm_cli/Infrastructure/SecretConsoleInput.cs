using System.Text;

namespace fsc_adm_cli.Infrastructure;

internal static class SecretConsoleInput
{
    public static Task<string> ReadTwoFactorCodeAsync(CancellationToken cancellationToken)
    {
        var configured = Environment.GetEnvironmentVariable("FSC_ADMIN_TWO_FACTOR_CODE");
        return string.IsNullOrWhiteSpace(configured)
            ? ReadAsync("Verification or recovery code: ", cancellationToken)
            : Task.FromResult(configured);
    }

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

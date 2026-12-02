// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net.Http;
using System.Text.Json;

namespace Fsc.Client;

/// <summary>Runs a CLI operation with console cancellation and maps known failures to exit codes.</summary>
internal static class CliExecution
{
    /// <summary>Runs the selected command until it finishes or the user interrupts it.</summary>
    /// <param name="execute">Selected command callback receiving the console cancellation token.</param>
    /// <returns>Command exit code, including 130 for console cancellation.</returns>
    public static async Task<int> RunAsync(Func<CancellationToken, Task<int>> execute)
    {
        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += Cancel;
        try
        {
            return await execute(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Operation cancelled.");
            return 130;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("The service request timed out.");
            return 1;
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }
}

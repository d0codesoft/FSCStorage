// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Operations;

namespace scp_fs_cli
{
    /// <summary>Formats the file client command catalog for the console.</summary>
    public static class PrintHelp
    {
        /// <summary>Writes the application help and the registered command signatures to standard output.</summary>
        /// <param name="appName">Executable name shown in the usage text.</param>
        /// <param name="description">Application description shown above command details.</param>
        /// <param name="managerOperation">Registered commands to enumerate in help order.</param>
        public static void Print(string appName, string description, ManagerOperation managerOperation)
        {
            Console.WriteLine("Description:");
            Console.WriteLine($"  {description}");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine($"  {appName} [command] [options]");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  --version       Show version information");
            Console.WriteLine("  -?, -h, --help  Show help and usage information");
            Console.WriteLine();
            Console.WriteLine("Commands:");

            foreach (var operation in managerOperation.Operations)
                Console.WriteLine($"  {operation.UsageSignature,-18} {operation.Description}");
        }
    }
}

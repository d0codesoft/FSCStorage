// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using fsc_adm_cli.Operations;

namespace fsc_adm_cli
{
    /// <summary>Formats the administrative command catalog and login options for the console.</summary>
    public static class PrintHelp
    {
        /// <summary>Writes the application help and the registered command signatures to standard output.</summary>
        /// <param name="appName">Executable name shown in the usage text.</param>
        /// <param name="version">Assembly version displayed by the help command.</param>
        /// <param name="description">Application description shown above command details.</param>
        /// <param name="managerOperation">Registered commands to enumerate in help order.</param>
        public static void Print(string appName, string version, string description, ManagerOperation managerOperation)
        {
            Console.WriteLine($"{appName} v{version}");
            Console.WriteLine(description);
            Console.WriteLine();
            Console.WriteLine("Global options:");
            Console.WriteLine("  -h, --help, /?         Show help and usage information");
            Console.WriteLine("  --service-url <url>    HTTPS service URL (fallback: FSC_SERVICE_URL, then https://localhost:5771)");
            Console.WriteLine("  --admin-conf <path>    Path to admin JSON (fallback: FSC_ADMIN_CONF, then auto-detect)");
            Console.WriteLine("  --use-recovery-code   Use a recovery code for the two-factor challenge");
            Console.WriteLine("  Login/password: admin.conf Name/Password or FSC_ADMIN_LOGIN/FSC_ADMIN_PASSWORD.");
            Console.WriteLine("  Two-factor codes use hidden input or FSC_ADMIN_TWO_FACTOR_CODE; never command-line arguments.");
            Console.WriteLine();
            Console.WriteLine($$"""
                Example:
                  {{appName}} list-all --service-url "https://IP:PORT" --admin-conf "C:\cfg\admin.json"

                Example admin.json (the CLI prompts for the password):
                  { "Name": "<admin login>" }

                For file operations using an API token, see scp_fs_cli --help.
                """);
            Console.WriteLine();
            Console.WriteLine("Operations:");

            foreach (var op in managerOperation.Operations)
            {
                Console.WriteLine($"  {op.Key,-20} {op.Description}");
            }

            Console.WriteLine();
            Console.WriteLine("Usage details:");
            foreach (var op in managerOperation.Operations)
            {
                Console.WriteLine();
                Console.WriteLine(op.Usage);
            }
        }
    }
}

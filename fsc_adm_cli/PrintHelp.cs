using fsc_adm_cli.Operations;

namespace fsc_adm_cli
{
    public static class PrintHelp
    {
        public static void Print(string appName, string version, string description, ManagerOperation managerOperation)
        {
            Console.WriteLine($"{appName} v{version}");
            Console.WriteLine(description);
            Console.WriteLine();
            Console.WriteLine("Global options:");
            Console.WriteLine("  --service-url <url>    HTTPS service URL (default: https://localhost:5771)");
            Console.WriteLine("  --admin-conf <path>    Path to admin.conf (default: auto-detect)");
            Console.WriteLine("  --use-recovery-code   Use a recovery code for the two-factor challenge");
            Console.WriteLine("  Login/password: admin.conf Name/Password or FSC_ADMIN_LOGIN/FSC_ADMIN_PASSWORD.");
            Console.WriteLine("  Two-factor codes use hidden input or FSC_ADMIN_TWO_FACTOR_CODE; never command-line arguments.");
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

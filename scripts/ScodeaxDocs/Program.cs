// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace ScodeaxDocs;

/// <summary>
/// Provides command-line entry points for repository documentation checks.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Runs a documentation audit, header insertion, or source preservation check.
    /// </summary>
    /// <param name="args">Command, optional snapshot path, and optional Git root.</param>
    /// <returns>Zero on success, one for violations, or two for an invocation error.</returns>
    private static int Main(string[] args)
    {
        try
        {
            var arguments = args.ToList();
            var rootIndex = arguments.IndexOf("--root");
            var root = Environment.CurrentDirectory;
            if (rootIndex >= 0)
            {
                if (rootIndex + 1 >= arguments.Count)
                    throw new ArgumentException("--root requires a directory.");
                root = Path.GetFullPath(arguments[rootIndex + 1]);
                arguments.RemoveRange(rootIndex, 2);
            }
            root = Repository.Run(root, "git", "-c", $"safe.directory={root.Replace('\\', '/')}",
                "rev-parse", "--show-toplevel").TrimEnd('\r', '\n');
            var paths = Repository.Paths(root);
            var sources = paths.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(path => SourceFile.Read(root, path)).ToArray();
            var inventory = sources.Select(source => (Source: source, Reason: Repository.Exclusion(source))).ToArray();
            var eligible = inventory.Where(entry => entry.Reason is null).Select(entry => entry.Source).ToArray();

            var command = arguments.Count > 0 ? arguments[0] : "verify";
            switch ((command, arguments.Count))
            {
                case ("snapshot", 2):
                    Preservation.Snapshot(Path.GetFullPath(arguments[1]), sources);
                    Console.WriteLine($"Source files snapshotted: {sources.Length}");
                    return 0;
                case ("preserve", 2):
                    return Preservation.Check(Path.GetFullPath(arguments[1]), sources);
                case ("normalize-headers", 1):
                    var updated = Repository.NormalizeHeaders(root, eligible);
                    Console.WriteLine($"Headers inserted: {updated}");
                    var unresolved = eligible.Select(source => SourceFile.Read(root, source.Path))
                        .Select(source => (source.Path, Issue: Repository.HeaderIssue(source)))
                        .Where(result => result.Issue is not null).ToArray();
                    foreach (var (path, issue) in unresolved)
                        Console.WriteLine($"{path}: {issue}");
                    return unresolved.Length == 0 ? 0 : 1;
                case ("inventory", 1):
                case ("verify", 0):
                case ("verify", 1):
                    Console.WriteLine($"C# files discovered: {sources.Length}");
                    Console.WriteLine($"Eligible C# files: {eligible.Length}");
                    Console.WriteLine($"Excluded C# files: {sources.Length - eligible.Length}");
                    Console.WriteLine($"Generated or workspace C# files excluded: {inventory.Count(entry => entry.Reason?.StartsWith("Generated", StringComparison.Ordinal) == true)}");
                    Console.WriteLine($"Third-party C# files excluded: {inventory.Count(entry => entry.Reason == "Third-party directory")}");
                    Console.WriteLine($"Licensing exceptions: {inventory.Count(entry => entry.Reason == "Unresolved copyright ownership")}");
                    var compliant = eligible.Count(source => Repository.HeaderIssue(source) is null);
                    Console.WriteLine($"Compliant copyright headers: {compliant}/{eligible.Length}");
                    foreach (var (source, reason) in inventory.Where(entry => entry.Reason is not null))
                        Console.WriteLine($"{source.Path}: excluded ({reason})");
                    if (command == "inventory")
                        return 0;
                    var context = CompilationContext.Load(root, paths, eligible);
                    foreach (var warning in context.Fallbacks)
                        Console.WriteLine(warning);
                    var coverage = new Coverage();
                    foreach (var source in eligible)
                        coverage.Check(source, context.For(source));
                    return coverage.Report();
                default:
                    throw new ArgumentException("Unknown command or unexpected arguments.");
            }
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine("Usage: ScodeaxDocs [verify|inventory|normalize-headers|snapshot <directory>|preserve <directory>] [--root <repository>]");
            return 2;
        }
    }
}

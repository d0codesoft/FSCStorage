// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text.Json;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ScodeaxDocs;

/// <summary>
/// Provides the source trees and semantic models used to check documentation contracts.
/// </summary>
internal sealed class CompilationContext
{
    /// <summary>
    /// Maps a repository path to its first deterministic project binding.
    /// </summary>
    private readonly Dictionary<string, (CSharpCompilation Compilation, SyntaxTree Tree)> bindings =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Explains project contexts that the SDK could not provide.
    /// </summary>
    internal List<string> Fallbacks { get; } = [];

    /// <summary>
    /// Loads the SDK's C# compiler arguments and supplies a standalone context for remaining files.
    /// </summary>
    /// <param name="root">Git working tree root.</param>
    /// <param name="paths">Git inventory containing the project files.</param>
    /// <param name="sources">Eligible source inventory.</param>
    /// <returns>The compilation contexts by source path.</returns>
    internal static CompilationContext Load(string root, IEnumerable<string> paths, SourceFile[] sources)
    {
        var context = new CompilationContext();
        var projects = paths.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        var fullSources = sources.ToDictionary(source => Path.GetFullPath(source.Path, root), PathComparer());
        foreach (var project in projects)
        {
            try
            {
                context.LoadProject(root, project, fullSources);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException or
                ArgumentException or KeyNotFoundException)
            {
                context.Fallbacks.Add($"{project}: SDK project context unavailable ({exception.Message.Split('\n')[0]})");
            }
        }

        var unbound = sources.Where(source => !context.bindings.ContainsKey(source.Path)).ToArray();
        if (unbound.Length == 0)
            return context;
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path));
        var trees = unbound.Select(source => source.Parse()).ToArray();
        var compilation = CSharpCompilation.Create("StandaloneSources", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var tree in trees)
            context.bindings.Add(tree.FilePath, (compilation, tree));
        context.Fallbacks.Add($"{unbound.Length} file(s) use a standalone .NET semantic context");
        return context;
    }

    /// <summary>
    /// Returns the semantic model for the selected source file.
    /// </summary>
    /// <param name="source">Source with a project or standalone binding.</param>
    /// <returns>The Roslyn semantic model.</returns>
    internal SemanticModel For(SourceFile source)
    {
        var (compilation, tree) = bindings[source.Path];
        return compilation.GetSemanticModel(tree);
    }

    /// <summary>
    /// Requests a project's compiler inputs without running its compiler or building references.
    /// </summary>
    /// <param name="root">Git working tree root.</param>
    /// <param name="project">Git-relative project path.</param>
    /// <param name="sources">Eligible files by absolute path.</param>
    private void LoadProject(string root, string project, Dictionary<string, SourceFile> sources)
    {
        var data = Repository.Run(root, "dotnet", "msbuild", project, "-nologo", "-t:Compile",
            "-p:Configuration=Release", "-p:DesignTimeBuild=true", "-p:BuildProjectReferences=false",
            "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true",
            "-p:NonExistentFile=__ScodeaxDocsInputsOnly__/__ForceCompilerArguments__", "-getItem:CscCommandLineArgs");
        var start = data.IndexOf('{');
        if (start < 0)
            throw new InvalidOperationException("SDK did not return compiler arguments.");
        using var json = JsonDocument.Parse(data[start..]);
        var values = json.RootElement.GetProperty("Items").GetProperty("CscCommandLineArgs");
        if (values.GetArrayLength() == 0)
            throw new InvalidOperationException("SDK returned no compiler arguments.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(project, root))!;
        var arguments = CSharpCommandLineParser.Default.Parse(values.EnumerateArray()
            .Select(value => value.GetProperty("Identity").GetString()!), directory, RuntimeEnvironment(), null);
        var trees = new List<SyntaxTree>();
        var sourceTrees = new List<SyntaxTree>();
        foreach (var input in arguments.SourceFiles)
        {
            if (sources.TryGetValue(input.Path, out var source))
            {
                var tree = source.Parse(arguments.ParseOptions);
                trees.Add(tree);
                sourceTrees.Add(tree);
            }
            else if (File.Exists(input.Path))
            {
                trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(input.Path), arguments.ParseOptions, input.Path));
            }
        }
        if (sourceTrees.Count == 0)
            return;

        var references = arguments.MetadataReferences.Select(reference =>
                (Path: Path.GetFullPath(reference.Reference, directory), reference.Properties))
            .Where(reference => File.Exists(reference.Path))
            .Select(reference => MetadataReference.CreateFromFile(reference.Path, reference.Properties,
                File.Exists(Path.ChangeExtension(reference.Path, ".xml"))
                    ? new SidecarDocumentation(Path.ChangeExtension(reference.Path, ".xml"))
                    : null));
        var compilation = CSharpCompilation.Create(arguments.CompilationName ?? Path.GetFileNameWithoutExtension(project), trees,
            references, arguments.CompilationOptions);
        foreach (var tree in sourceTrees)
            bindings.TryAdd(tree.FilePath, (compilation, tree));
    }

    /// <summary>
    /// Gets the running .NET framework directory for compiler argument resolution.
    /// </summary>
    /// <returns>The directory containing the runtime core library.</returns>
    private static string RuntimeEnvironment() => Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    /// <summary>
    /// Selects path equality matching the host's path conventions.
    /// </summary>
    /// <returns>Case-insensitive equality on Windows and ordinal equality on other hosts.</returns>
    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Reads reference documentation from an SDK or assembly XML sidecar on demand.
    /// </summary>
    /// <param name="path">Absolute path of the XML sidecar.</param>
    private sealed class SidecarDocumentation(string path) : DocumentationProvider
    {
        /// <summary>
        /// Loads only the requested reference's documentation, at its first use.
        /// </summary>
        private readonly Lazy<Dictionary<string, string>> entries = new(() =>
            XDocument.Load(path).Descendants("member")
                .Where(member => member.Attribute("name") is not null)
                .GroupBy(member => member.Attribute("name")!.Value, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().ToString(), StringComparer.Ordinal));

        /// <summary>
        /// Looks up the XML documentation for a metadata declaration.
        /// </summary>
        /// <param name="documentationMemberId">Canonical member identifier from the compiler.</param>
        /// <param name="preferredCulture">Culture preferred by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the compiler.</param>
        /// <returns>The XML member element, or an empty string if no entry exists.</returns>
        protected override string GetDocumentationForSymbol(string documentationMemberId, CultureInfo preferredCulture,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return entries.Value.GetValueOrDefault(documentationMemberId) ?? "";
        }

        /// <summary>
        /// Compares providers by the sidecar they read.
        /// </summary>
        /// <param name="obj">Object to compare with this provider.</param>
        /// <returns>Whether the providers read the same path.</returns>
        public override bool Equals(object? obj) =>
            obj is SidecarDocumentation other && PathComparer().Equals(path, other.Path);

        /// <summary>
        /// Computes the path hash used when Roslyn compares references.
        /// </summary>
        /// <returns>The sidecar path hash.</returns>
        public override int GetHashCode() => PathComparer().GetHashCode(path);

        /// <summary>
        /// Gets the absolute path of the documentation sidecar.
        /// </summary>
        private string Path => path;
    }
}

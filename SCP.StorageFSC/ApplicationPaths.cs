// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Serilog;

/// <summary>Holds the absolute directories required by the server for persisted state, logs, data and temporary artifacts.</summary>
public sealed class ApplicationPaths
{
    /// <summary>Gets or sets the server data root containing persisted database and configuration files.</summary>
    public required string BasePath { get; init; }
    /// <summary>Gets or sets the absolute directory used for server log files.</summary>
    public required string LogsPath { get; init; }
    /// <summary>Gets or sets the absolute directory used to store managed file content.</summary>
    public required string DataPath { get; init; }
    /// <summary>Gets or sets the absolute directory used to stage temporary files.</summary>
    public required string TempPath { get; init; }

    /// <summary>Resolves and creates the server directories using configured paths and an optional base override.</summary>
    /// <param name="configuration">Settings containing the configured base, data, log and temporary directory paths.</param>
    /// <param name="rootPath">Base path override or resolved root directory available for substitutions, when supplied.</param>
    /// <returns>Absolute directory paths used by the running server.</returns>
    public static ApplicationPaths FromConfiguration(
        IConfiguration configuration,
        string? rootPath = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var basePath = ResolvePath(
            rootPath ?? configuration["Paths:BasePath"],
            "storage",
            null);

        var applicationPaths = new ApplicationPaths
        {
            BasePath = basePath,
            LogsPath = ResolvePath(configuration["Paths:LogsPath"], "{Root}/logs", basePath),
            DataPath = ResolvePath(configuration["Paths:DataPath"], "{Root}/data", basePath),
            TempPath = ResolvePath(configuration["Paths:TempPath"], "{Root}/temp", basePath)
        };

        return applicationPaths;
    }

    /// <summary>Expands path tokens, resolves a configured or default path and ensures the directory exists.</summary>
    /// <param name="configuredPath">Configured directory value, which may contain a supported path token.</param>
    /// <param name="defaultPath">Default directory template used when configuration does not supply a path.</param>
    /// <param name="rootPath">Base path override or resolved root directory available for substitutions, when supplied.</param>
    /// <returns>Absolute normalized directory path after expansion and creation.</returns>
    private static string ResolvePath(
        string? configuredPath,
        string defaultPath,
        string? rootPath)
    {
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? defaultPath
            : configuredPath;

        path = ExpandTokens(path, rootPath);

        path = path
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(AppContext.BaseDirectory, path);
        }

        path = Path.GetFullPath(path);

        EnsureDirectoryExists(path);

        return path;
    }

    /// <summary>Resolves a template beginning with a recognized token relative to the supplied directory.</summary>
    /// <param name="template">Path text beginning with the token to replace, or an already independent path.</param>
    /// <param name="basePath">Directory that replaces the recognized beginning of the template.</param>
    /// <param name="token">Leading path marker expanded against the supplied base directory.</param>
    /// <returns>Absolute path after applying the matching token or resolving the input path.</returns>
    public static string ResolveTemplatePath(string template, string basePath, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        if (!template.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(template);

        var relativePart = template[token.Length..]
            .TrimStart('\\', '/');

        return Path.GetFullPath(Path.Combine(basePath, relativePart));
    }

    /// <summary>Substitutes a recognized application-data or storage-root token in the path.</summary>
    /// <param name="path">Configured path to inspect for a supported prefix.</param>
    /// <param name="rootPath">Base path override or resolved root directory available for substitutions, when supplied.</param>
    /// <returns>Path with the recognized leading token expanded, or the original path if no token matched.</returns>
    private static string ExpandTokens(string path, string? rootPath)
    {
        if (path.StartsWith("{Root}", StringComparison.OrdinalIgnoreCase) 
            && !string.IsNullOrWhiteSpace(rootPath))
        {
            path = ResolveTemplatePath(path, rootPath, "{Root}");
        }

        if (path.StartsWith("{CommonApplicationData}", StringComparison.OrdinalIgnoreCase))
        {
            path = ResolveTemplatePath(path, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "{CommonApplicationData}");
        }

        if (path.StartsWith("{LocalApplicationData}", StringComparison.OrdinalIgnoreCase))
        {
            path = ResolveTemplatePath(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "{LocalApplicationData}");
        }

        if (path.StartsWith("{LocalApplicationData}", StringComparison.OrdinalIgnoreCase))
        {
            path = ResolveTemplatePath(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "{LocalApplicationData}");
        }

        if (path.StartsWith("{ApplicationData}", StringComparison.OrdinalIgnoreCase))
        {
            path = ResolveTemplatePath(path, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "{ApplicationData}");
        }

        if (path.StartsWith("{MyDocuments}", StringComparison.OrdinalIgnoreCase))
        {
            path = ResolveTemplatePath(path, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "{MyDocuments}");    
        }

        return path;
    }

    /// <summary>Creates the directory when missing and wraps supported filesystem failures with the directory path.</summary>
    /// <param name="path">Absolute directory path to initialize.</param>
    private static void EnsureDirectoryExists(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Failed to create directory: {path}",
                ex);
        }
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Common
{
    /// <summary>Normalizes file names and resolves file storage paths within their configured roots.</summary>
    public static class FileStoragePathBuilder
    {
        /// <summary>Partitions a validated SHA-256 name into two directory levels and retains the normalized file extension.</summary>
        /// <param name="sha256">Exactly 64 hexadecimal characters representing the verified content digest.</param>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <returns>Relative content path for the digest and normalized file extension.</returns>
        /// <exception cref="ArgumentException">The digest or file name fails storage validation.</exception>
        public static string BuildStorageRelativePath(string sha256, string fileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
            ArgumentNullException.ThrowIfNull(fileName);

            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                throw new ArgumentException("SHA256 must contain exactly 64 hexadecimal characters.", nameof(sha256));

            fileName = NormalizeFileName(fileName);

            var extension = Path.GetExtension(fileName);
            var level1 = sha256[..2];
            var level2 = sha256.Substring(2, 2);

            return Path.Combine(level1, level2, $"{sha256}{extension}");
        }

        /// <summary>Strips path segments and validates the last component against the storage name rules.</summary>
        /// <param name="fileName">Original file name submitted with the file content.</param>
        /// <returns>Validated final file name component without parent segments.</returns>
        /// <exception cref="ArgumentException">The supplied file name is empty or has an invalid final component.</exception>
        public static string NormalizeFileName(string fileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            var name = fileName.Replace('\\', '/').Split('/')[^1];
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Length > 255 ||
                name.Any(c => char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') ||
                name.EndsWith('.') || name.EndsWith(' '))
                throw new ArgumentException("File name is invalid.", nameof(fileName));
            return name;
        }

        /// <summary>Resolves a candidate path below the configured root and rejects existing symbolic links or junctions in its descendants.</summary>
        /// <param name="rootPath">Configured storage directory that must contain the resolved path.</param>
        /// <param name="storagePath">Stored or supplied path to resolve under the configured root.</param>
        /// <param name="allowRooted">True to permit an absolute input that still resolves below the configured root.</param>
        /// <returns>An absolute path that is below the root and does not traverse an existing reparse point there.</returns>
        /// <exception cref="InvalidOperationException">The path violates the relative-path policy, escapes the root or contains a reparse point below the root.</exception>
        public static string ResolveUnderRoot(string rootPath, string storagePath, bool allowRooted = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(storagePath);
            var normalized = storagePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (!allowRooted && (Path.IsPathRooted(normalized) || normalized.Contains(':')))
                throw new InvalidOperationException("Storage path must be relative to its configured root.");

            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            var fullPath = Path.GetFullPath(Path.Combine(root, normalized));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (string.Equals(fullPath, root, comparison) || !fullPath.StartsWith(rootPrefix, comparison))
                throw new InvalidOperationException("Storage path escapes its configured root.");

            // Existing entries below the root must not redirect reads/deletes through a symlink or junction.
            var entry = fullPath;
            while (!string.Equals(entry, root, comparison))
            {
                try
                {
                    if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Storage path contains a symbolic link or junction.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                entry = Path.GetDirectoryName(entry)!;
            }
            return fullPath;
        }
    }
}

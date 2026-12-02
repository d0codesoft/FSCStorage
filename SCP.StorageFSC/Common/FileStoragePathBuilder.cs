namespace scp.filestorage.Common
{
    public static class FileStoragePathBuilder
    {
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

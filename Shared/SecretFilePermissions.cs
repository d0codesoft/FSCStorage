// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FscStorage.Security;

/// <summary>Restricts file access for credentials and other sensitive artifacts using platform-specific permissions.</summary>
internal static class SecretFilePermissions
{
    /// <summary>Restricts an existing file to the permitted local identities.</summary>
    /// <param name="path">Path to the sensitive file whose permissions are replaced.</param>
    /// <param name="readerAccount">Optional Windows account granted read access in addition to the default identities.</param>
    public static void ProtectFile(string path, string? readerAccount = null)
    {
        if (OperatingSystem.IsWindows())
            new FileInfo(path).SetAccessControl(CreateWindowsSecurity(readerAccount));
        else
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Creates a file with restricted access before any sensitive bytes are written.</summary>
    /// <param name="path">Path at which to create a new protected file. The file must not exist.</param>
    /// <param name="readerAccount">Optional Windows account granted read access in addition to the default identities.</param>
    /// <returns>The opened file stream. The caller owns and disposes it.</returns>
    public static FileStream CreateNewFile(string path, string? readerAccount = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Read | FileSystemRights.Write,
                FileShare.None, 4096, FileOptions.None, CreateWindowsSecurity(readerAccount));
        }

        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
    }

    /// <summary>Builds a protected Windows ACL for the current identity, system, administrators and an optional reader.</summary>
    /// <param name="readerAccount">Optional Windows account granted read access in addition to the default identities.</param>
    /// <returns>ACL with inheritance disabled and the selected access rules.</returns>
    [SupportedOSPlatform("windows")]
    private static FileSecurity CreateWindowsSecurity(string? readerAccount)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        AddRule(identity.User!, FileSystemRights.FullControl);
        AddRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        AddRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        if (!string.IsNullOrWhiteSpace(readerAccount))
        {
            var normalizedAccount = readerAccount.StartsWith(@".\", StringComparison.Ordinal)
                ? Environment.MachineName + readerAccount[1..]
                : readerAccount;
            var reader = string.Equals(normalizedAccount, "LocalSystem", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)
                : (SecurityIdentifier)new NTAccount(normalizedAccount).Translate(typeof(SecurityIdentifier));
            AddRule(reader, FileSystemRights.Read);
        }

        return security;

        void AddRule(SecurityIdentifier principal, FileSystemRights rights) =>
            security.AddAccessRule(new FileSystemAccessRule(principal, rights, AccessControlType.Allow));
    }
}

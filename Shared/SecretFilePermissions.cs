using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FscStorage.Security;

internal static class SecretFilePermissions
{
    public static void ProtectFile(string path, string? readerAccount = null)
    {
        if (OperatingSystem.IsWindows())
            new FileInfo(path).SetAccessControl(CreateWindowsSecurity(readerAccount));
        else
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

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

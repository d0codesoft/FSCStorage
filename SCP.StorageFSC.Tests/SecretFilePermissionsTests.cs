// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using FscStorage.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises permission changes for newly created and existing files that hold secrets.
/// </summary>
public sealed class SecretFilePermissionsTests
{
    /// <summary>
    /// Verifies that a newly created secret receives restricted permissions at creation.
    /// </summary>
    [Fact]
    public void CreateNewFile_ProtectsSecretAtCreation()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-secret-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = SecretFilePermissions.CreateNewFile(path))
            {
                stream.Write("secret"u8);
            }

            Assert.Equal("secret", File.ReadAllText(path));
            AssertRestricted(path);
            Assert.Throws<IOException>(() => SecretFilePermissions.CreateNewFile(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies that protecting an existing secret removes general read access.
    /// </summary>
    [Fact]
    public void ProtectFile_RemovesBroadReadAccess()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-secret-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(path, "secret");
            if (OperatingSystem.IsWindows())
            {
                var security = new FileInfo(path).GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
                new FileInfo(path).SetAccessControl(security);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            }

            SecretFilePermissions.ProtectFile(path);

            AssertRestricted(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Verifies that a designated service account can read the secret without acquiring write permission.
    /// </summary>
    [Fact]
    public void ProtectFile_GrantsServiceAccountReadWithoutWrite()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = Path.Combine(Path.GetTempPath(), "fsc-secret-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(path, "secret");
            var serviceSid = new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null);
            var serviceAccount = (NTAccount)serviceSid.Translate(typeof(NTAccount));

            SecretFilePermissions.ProtectFile(path, serviceAccount.Value);

            var serviceRules = new List<FileSystemAccessRule>();
            foreach (FileSystemAccessRule rule in new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.IdentityReference.Equals(serviceSid))
                    serviceRules.Add(rule);
            }
            var serviceRule = Assert.Single(serviceRules);
            Assert.Equal(AccessControlType.Allow, serviceRule.AccessControlType);
            Assert.Equal(FileSystemRights.Read, serviceRule.FileSystemRights & FileSystemRights.Read);
            Assert.Equal((FileSystemRights)0, serviceRule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Checks that the fixture secret denies broad access under the current operating system.
    /// </summary>
    /// <param name="path">Path to the file whose permissions are inspected.</param>
    private static void AssertRestricted(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            using var identity = WindowsIdentity.GetCurrent();
            var allowed = new HashSet<string>
            {
                identity.User!.Value,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value
            };
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
                Assert.Contains(rule.IdentityReference.Value, allowed);
            }
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}

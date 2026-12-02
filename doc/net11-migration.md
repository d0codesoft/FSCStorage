# .NET 11 migration

The server, Blazor UI, both CLIs, tests and installer helper now target `net11.0`.
Direct Microsoft/System runtime packages use `11.0.0`; WiX SDK and extensions remain
`7.0.1`. No SQL schema, stored GUID format, UTC handling or filesystem format changes
are part of this framework migration.

`global.json` selects SDK `11.0.100` or a later stable .NET 11 feature band. Install
the .NET 11 SDK on build hosts. Framework-dependent installations require .NET 11
and ASP.NET Core 11 runtimes. Self-contained publications include their runtime.
The Ubuntu installer now installs/checks `dotnet-sdk-11.0`. Windows and Linux
publishing scripts continue deriving the framework from the project.

The obsolete Blazor debugging middleware and `inspectUri` launch setting were
removed. Start browser debugging through the IDE. .NET 11's additional Blazor
analyzers initially reported authentication-state subscription and unguarded JS
interop warnings (`BL0013`, `BL0016`). These have subsequently been fixed without
suppression: user state follows authentication events, subscriptions are disposed,
JS storage failures are handled without caching an unsaved token, and failed browser
confirmation cancels deletion. Theme failures show a recoverable message.

Before deployment, verify host OS/CPU compatibility, including the .NET 11
`x86-64-v2` minimum, and test native PDF/image processing on Linux. References:
[Microsoft breaking changes](https://learn.microsoft.com/en-us/dotnet/core/compatibility/11),
[hardware requirements](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements).

For rollback, stop the service and restore the previous complete .NET 10 publication
and its service configuration. Keep backups of `storage.db`, file data and the
Data Protection key ring together. Do not delete the previous publication or its
runtime until rollout validation finishes; do not run two service processes against
the same database/storage directory. Existing framework-only data needs no conversion.

MSI generation still requires the environment owner's acceptance of the WiX 7
OSMF EULA (`WIX7015`). No acceptance flag or WiX downgrade is included.

## Verification (2026-12-02)

- Test project and all referenced applications build on .NET 11 with no errors.
  The first migration rebuild reported ten Blazor analyzer warnings; all have since
  been corrected as described above, with regression coverage for state and storage.
- `dotnet test FSCStorage.slnx -c Release`: 195 passed, 1 Linux-only filesystem
  permission test skipped on Windows, 0 failed. The test host runs `net11.0`.
- Self-contained server/UI publication succeeded for `linux-x64` and `win-x64`;
  the Windows admin CLI and installer helper were also published successfully.
  Linux publication was cross-built on Windows and was not executed on Linux.
- The published Windows server passed an isolated live check: schema initialization,
  HTTPS login and secure cookie, HTTP rejection, administrator settings, file
  upload/download, multipart merge/SHA-256, hidden physical paths, 64 KiB auth body
  limit and secret-log redaction.
- NuGet auditing of all solution projects reported no known vulnerable direct or
  transitive dependencies. Bash installer syntax and PowerShell publisher syntax passed.
- `dotnet build FSCStorage.slnx -c Release` compiled and published the applications;
  its only failing step was MSI generation with the existing `WIX7015` prerequisite.

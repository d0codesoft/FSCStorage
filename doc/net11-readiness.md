# .NET 11 readiness assessment

Historical feasibility assessment from 2026-12-02. The user subsequently authorized
the migration; the working repository now targets `net11.0`. See
[the migration record](net11-migration.md) for current requirements and verification.
The isolated experiment and recommendation below record the earlier assessment.

## Finding

Migration is technically feasible: an isolated source copy retargeted to .NET 11
restored, built the server, Blazor UI, both CLIs and tests, and passed 195 tests
(one Linux-only test skipped on Windows; zero failed). The installer helper also
built successfully. No application source changes were needed for these checks.

.NET 11 was released on November 10, 2026. Microsoft lists it as STS, supported
through November 14, 2028. .NET 10 LTS currently has the same support end date, so
moving to 11 does not extend this application's support window. Sources:
[official support policy](https://dotnet.microsoft.com/en-us/platform/support/policy),
[release announcement](https://devblogs.microsoft.com/dotnet/announcing-dotnet-11/).

Recommendation: retain .NET 10 for this change; perform a separate .NET 11
migration when its runtime or platform benefits justify deployment validation.
Successful compilation and unit tests are evidence of compatibility, not a
production deployment certification.

## Experiment

The source snapshot included current modified and untracked source, including
security tests and shared source files. `.git`, `bin`, `obj`, `publish`, `.vs`,
`node_modules` and `TestResults` were excluded. Original project files and
`AGENTS.md` were not changed by this assessment.

Machine: Windows x64; SDK `11.0.100`; installed .NET and ASP.NET Core runtimes
`10.0.15` and `11.0.0`. The tests' runtime configuration explicitly targets
`net11.0` / `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` `11.0.0`.

Only these changes were made in the temporary copy:

- Retarget all six C# projects from `net10.0` to `net11.0`: server, UI, admin CLI,
  file CLI, test project and installer helper.
- Update the twelve direct `Microsoft.*` / `System.*` package references at
  `10.0.15` to `11.0.0`: server WebAssembly hosting, OpenAPI, SQLite, Systemd,
  Windows Services, hashing, protected data; UI WebAssembly, development server,
  authentication; and `Microsoft.Extensions.Hosting` in each CLI.
- Retain other dependencies, including Dapper, Radzen, Serilog, Docnet and
  SkiaSharp. Retain all WiX SDK and extension references at `7.0.0`.

Commands executed in the temporary copy:

```powershell
dotnet build SCP.StorageFSC.Tests/SCP.StorageFSC.Tests.csproj -c Release
dotnet test SCP.StorageFSC.Tests/SCP.StorageFSC.Tests.csproj -c Release --no-build
dotnet build installer/FSCStorage.InstallerTool/FSCStorage.InstallerTool.csproj -c Release
dotnet publish SCP.StorageFSC/scp.filestorage.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64 /p:PublishSingleFile=false /p:BuildingMsi=true
dotnet publish SCP.StorageFSC/scp.filestorage.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64 /p:PublishSingleFile=false
```

| Check | Observed result |
| --- | --- |
| Test project and referenced applications build | Passed; 0 errors, 11 warnings |
| .NET 11 test execution | Passed: 195; skipped: 1; failed: 0; total: 196 |
| Installer helper build | Passed; 0 warnings, 0 errors |
| Windows x64 self-contained server/UI publish | Passed, including Blazor size optimization; not deployed |
| Linux x64 self-contained server/UI cross-publish | Passed on Windows; not executed on Linux |

The skipped test is `StorageSecurityTests.SecretKeyDirectory_IsPrivateOnLinux`.
The snapshot predates any concurrent UI changes made after the copy was taken.

## Remaining migration work

1. Change the six target frameworks and twelve package references described
   above in a dedicated migration change, and update `AGENTS.md` and README
   framework requirements together.
2. Update `scripts/install-fsc-storage.sh`: the SDK detection regex, package
   `dotnet-sdk-10.0`, and error message explicitly require version 10. Both
   PowerShell and shell publishing scripts derive the framework from the project;
   keep their `win-x64` / `linux-x64` publishing modes aligned.
3. Address compiler warning `ASPDEPR011`: remove `UseWebAssemblyDebugging()` from
   `SCP.StorageFSC/Program.cs` and obsolete `inspectUri` launch settings as part of
   the .NET 11 change. The build diagnostic says Blazor debugging is launched
   directly by Visual Studio / Visual Studio Code. The .NET 11 Blazor analyzers
   also report `BL0013` for authentication-state subscription and `BL0016` for
   unguarded JavaScript interop calls; review these before adopting warnings as
   errors.
4. Validate native PDF/image dependencies on actual Windows and Linux hosts.
   Exercise PDF preview generation, upload/download streaming, multipart recovery,
   SQLite GUID/UTC handlers, tenant authorization, API-token permissions and
   service startup/shutdown on both systems. Passing Windows tests does not verify
   Linux permissions, native library loading, or deployed browser behavior.
5. Validate client CPUs and deployment OS versions against Microsoft's .NET 11
   requirements. The x86/x64 minimum now requires `x86-64-v2`; older servers or
   VMs with masked CPU features can fail to start. See
   [minimum hardware changes](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
   and the [breaking-change catalog](https://learn.microsoft.com/en-us/dotnet/core/compatibility/11).
   In particular, review background-service failure/shutdown behavior and
   configuration handling, since this application has cleanup and multipart
   background services.
6. Run the required full Release solution build and tests, republish the final
   migration source and run startup checks for `win-x64` and `linux-x64`. The
   two successful server/UI publishes above do not test CLI/helper publishing
   or service deployment. Full MSI validation
   requires the environment owner to resolve the existing WiX `WIX7015` EULA
   prerequisite; this assessment does not accept that agreement or change WiX
   versions. Validate install/upgrade/uninstall before deployment.

No database migration or ORM change is required by the framework-only experiment.
Preserve Dapper handlers, BLOB GUID storage, UTC conventions and filesystem-backed
streaming when performing the eventual migration.

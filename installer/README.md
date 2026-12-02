# FSC Storage WiX Installer

This folder contains a WiX Toolset MSI project for installing FSC Storage as a Windows service.

## Prerequisites

- .NET SDK compatible with the service target framework.
- WiX Toolset SDK restored by `dotnet build`.
- WiX 7 requires explicit acceptance of its [OSMF EULA](https://docs.firegiant.com/wix/osmf/).
  Confirm the applicable terms and maintenance-fee requirements before accepting it.
  Without acceptance, MSI generation fails with `WIX7015`; the repository does not
  accept the EULA automatically. Keep SDK and extension references at `7.0.1`.

If you also want the WiX command-line tool available globally:

```powershell
dotnet tool install --global wix
```

## Build

From the repository root:

```powershell
dotnet build .\installer\FSCStorage.Installer.wixproj -c Release
```

The installer project publishes the service and admin CLI for `win-x64` before building the MSI. The default publish mode is self-contained, so the target server does not need a separate .NET runtime installation.

The MSI output is written under:

```text
bin\x64\Release\en-US\
bin\x64\Release\uk-UA\
```

The installer UI is localized in English and Ukrainian and uses the standard flow:

- welcome dialog with FSC Storage description and product artwork;
- license agreement dialog using `assets\license.rtf`;
- installation directory selection;
- data directory selection;
- HTTP/HTTPS transport selection;
- Windows service account selection;
- confirmation dialog.

## Service Details

- Install directory: `C:\Program Files\FSCStorage`
- Service name: `fsc-storage`
- Display name: `FSC Storage Service`
- Service account: `LocalSystem`
- Startup type: automatic
- Failure policy: restart on first and second failure

The MSI installs a single `appsettings.json`. During installation, it updates the
Kestrel endpoint configuration according to the selected transport mode:

- `Local backend for HTTPS proxy` (loopback port 5770; public access requires TLS)
- `HTTPS with existing PFX`
- `Generate self-signed certificate`

For production deployments, prefer DNS names and certificates issued by a trusted
corporate CA or by Let's Encrypt. The generated self-signed option is intended for
tests, isolated deployments, or environments where client machines can explicitly
trust the generated certificate.

See [TLS and secret transport](../docs/transport-security.md) for HTTPS/proxy setup,
client certificate trust, and installation secret handling. The installer restricts
appsettings and generated PFX files to the installing identity, SYSTEM,
Administrators, and read access for the selected service account. Settings persist
through upgrades using the permanent `NeverOverwrite` component; no shared temporary
copy containing certificate passwords is created. Older installations may have left
`FSCStorage.appsettings.backup.json` in their Windows temporary directory; remove that
legacy backup after verifying the installed configuration.

## Useful Commands

Install silently:

```powershell
msiexec /i .\bin\x64\Release\en-US\FSCStorage.msi /qn /l*v install.log
```

Uninstall silently:

```powershell
msiexec /x .\bin\x64\Release\en-US\FSCStorage.msi /qn /l*v uninstall.log
```

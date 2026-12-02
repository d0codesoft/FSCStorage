# Security changes and upgrade notes

This change addresses confirmed defects in TLS, authentication, tenant boundaries,
upload processing, secret files, and dependencies. Regression tests reproduce the
previous failures and exercise the corrected behavior.

## Deployment changes

- HTTPS is required, including local development and the web UI. Both CLIs validate
  certificates and reject redirects. Configure direct HTTPS or an explicitly trusted
  TLS proxy; see [transport configuration](../docs/transport-security.md).
- Bootstrap credentials are stored in `<Paths:BasePath>/admin.conf`, with private
  permissions. Existing `admin.conf` beside the binaries is secured and moved there.
  If the service account cannot change or move the old file, an administrator must
  move it into the data directory, grant the service account ownership/access, and
  remove the old copy before restarting. Two credential files cause startup to fail.
  Do not copy their contents into logs, tickets, or command arguments.
- Existing cookie sessions must sign in again. Schema V8 invalidates pending login
  challenges and adds security-stamp binding and consumed TOTP time steps. Back up
  `storage.db` before applying the versioned migration.
- Authentication POST requests are limited to 20 per minute per connection IP (after
  trusted proxy processing), with no waiting queue and a 64 KiB request body limit.
  Rejected floods receive `429`; oversized bodies receive `413`.
- Ordinary form uploads accept up to 128 MiB. Larger files use multipart upload.
  Multipart sessions default to 24 hours, may last at most seven days, and support
  at most 10,000 parts. Legacy sessions without an expiry expire after 24 hours.
- Multipart temporary files are reclaimed by the enabled cleanup worker. Failed
  deletion preserves database records for retry. Keep the cleanup worker enabled.
- Linux Data Protection keys are stored under a private `0700` directory; existing
  key files receive `0600`. Preserve the key ring when moving or backing up data.
- ImageSharp and PdfSharpCore have been replaced with SkiaSharp for
  raster/JPEG processing and PDF output. Windows and Linux native assets are included.
  PDF rendering rejects pages exceeding 32 million pixels before native allocation.

## Corrected boundaries

- Multipart upload, status, completion, and abort verify tenant ownership and the
  applicable read/write permission in the service layer.
- Uploads are serialized against completion/abort/expiry within the application
  process. Staged part replacements are published only after size and SHA-256
  validation; merge checks every part and the expected final SHA-256.
- Both multipart endpoints limit request/form buffering before model binding.
  Streamed data is bounded independently of the declared length.
- Web users no longer bypass admin-only tenant filters. Token validation rejects
  disabled or locked owners; inactive tenants cannot create a tenant context.
- Password and challenge counters update atomically. Authentication bookkeeping
  cannot overwrite a concurrent password reset or account deactivation.
- Login challenges and recovery codes cannot be reused. TOTP time steps are consumed
  atomically. Cookie sessions revalidate account state, security stamps, and roles.
- Unsafe browser requests validate their origin, including login. Authentication
  responses do not disclose whether the supplied account is inactive or locked.
- SQL logs omit parameter values. Audit IP addresses derive from the connection
  after trusted proxy handling, never directly from arbitrary forwarding headers.
- Storage paths reject traversal, alternate streams, symlinks, and junctions below
  the configured root. Filenames and SHA-256 values have platform-independent checks.
- Sensitive API responses use `no-store`; responses include `nosniff`. SMTP requires TLS.

## Operational limits

The storage directory is intended for one application process. In-process multipart
locks do not coordinate multiple hosts or processes sharing the same database/files.
Installer PFX passwords still pass through elevated helper process arguments; the
MSI log and file protections do not conceal them from a sufficiently privileged local
process. See the transport document for the precise installer limitation.

NuGet vulnerability auditing covers advisories known to the configured feed. It does
not establish the absence of undisclosed vulnerabilities or validate a deployed
reverse proxy, certificate trust store, filesystem ownership, or network configuration.

## Verification on 2026-12-02

- `dotnet test FSCStorage.slnx -c Release`: 195 passed, 1 Linux filesystem permission
  test skipped on the Windows host, 0 failed.
- `dotnet list FSCStorage.slnx package --vulnerable --include-transitive --format json`:
  no vulnerable direct or transitive packages reported for any solution project.
- Self-contained `linux-x64` and `win-x64` application publishing succeeded. Linux
  Skia/PDFium native files are present. No Linux runtime was available for execution.
- A temporary isolated run of the published Windows server exercised fresh schema
  initialization, HTTPS login/secure cookie, HTTP rejection, administrator settings,
  upload/download, multipart merge/SHA-256, private response paths, the authentication
  body limit, and absence of plain credentials/tokens/PFX passwords in application logs.
- `dotnet build FSCStorage.slnx -c Release`: application projects and publishing
  succeeded, but MSI generation is blocked by WiX `WIX7015` because the WiX 7 OSMF
  EULA has not been accepted in this build environment. WiX references remain `7.0.0`;
  EULA acceptance was not added to source or performed automatically.

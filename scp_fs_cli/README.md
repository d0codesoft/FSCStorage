# scp_fs_cli

Console client for uploading files to `scp.filestorage`.

## What it does

- reads server settings from `client.config`
- uploads files smaller than `200 MB` through `POST /api/file/upload`
- uploads larger files through multipart API
- retries failed multipart parts
- validates HTTPS certificates and supports an explicit SHA-256 pin for a private or self-signed server certificate
- shows progress with percent, current speed, and ETA
- computes full-file SHA-256 before `multipart/init`
- supports checking multipart status by `uploadId`

## client.config

Place `client.config` next to the built executable, or pass a custom path with `--config`.

```json
{
  "serviceUrl": "https://localhost:5770",
  "apiToken": "put-your-api-token-here",
  "tenantId": "00000000-0000-0000-0000-000000000000"
}
```

Fields:

- `serviceUrl` - base URL of `scp.filestorage`
- `apiToken` - API token for the request
- `tenantId` - tenant id used by the service and required by `multipart/init`
- `tenantGuid` - public tenant identifier sent in `X-Tenant-Id`, required when using an admin API token and included in the web export
- `serverCertificateSha256` - optional SHA-256 fingerprint of the exact server certificate (64 hexadecimal digits, with or without colons)

Obtain the fingerprint through a trusted channel. When configured, the pin is required for every connection. It can replace trust in the issuing CA while the HTTPS hostname and certificate validity are still checked. Update the pin when the server certificate is replaced.

## Commands

### Upload

```powershell
dotnet run --project scp_fs_cli -- upload "C:\data\report.pdf"
```

With options:

```powershell
dotnet run --project scp_fs_cli -- upload "C:\data\big.zip" --threads 4 --retries 5 --category docs --external-key order-123
```

Custom config:

```powershell
dotnet run --project scp_fs_cli -- upload "C:\data\big.zip" --config "C:\cfg\client.config"
```

### Multipart status

```powershell
dotnet run --project scp_fs_cli -- status "4f9ed5f4-8fe2-4b70-b5b6-bcb7b7040536"
```

With custom config:

```powershell
dotnet run --project scp_fs_cli -- status "4f9ed5f4-8fe2-4b70-b5b6-bcb7b7040536" --config "C:\cfg\client.config"
```

## Build

```powershell
dotnet build scp_fs_cli/scp_fs_cli.csproj
```

## Publish

Windows x64:

```powershell
dotnet publish scp_fs_cli/scp_fs_cli.csproj -c Release -r win-x64 --self-contained false -o publish/scp_fs_cli/win-x64
```

Linux x64:

```powershell
dotnet publish scp_fs_cli/scp_fs_cli.csproj -c Release -r linux-x64 --self-contained false -o publish/scp_fs_cli/linux-x64
```

After publish, copy `client.config` to the output directory and fill in real values.

# Verify file transfers

The .NET 11 verification tool starts a published FSCStorage executable with a temporary database, a separate storage directory, and a pinned HTTPS certificate. Run it from the repository root after publishing the server for the host operating system.

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- ./publish/win-x64/scp.filestorage.exe --verify
```

On Linux, pass the published executable at `./publish/linux-x64/scp.filestorage`. The `--verify` suite exercises upload and download limits, concurrent admission, multipart integrity, recovery, and administrator monitoring. Use `--p2` to focus on settings updates and persisted revisions across a restart.

To collect runtime counters, add `--counters <path-to-dotnet-counters>`. To check the Windows portable Nginx profile, replace `--verify` with `--proxy-quick --nginx <path-to-nginx.exe>`. Match the proxy configuration to the [deployment guide](../deployment/bandwidth-and-proxy-configuration.md) when testing a real environment.

For browser checks, follow the [UI verification guide](../../scripts/UiVerification/README.md). Run the installer lifecycle and service checks on the target Windows version.

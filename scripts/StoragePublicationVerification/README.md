# Native cross-volume publication proof

This standalone .NET 11 harness loads the actual built server assembly, creates a private verified 512 KiB stage under the current process temporary directory, and publishes it under a unique child of the second argument. It first requires the native mover to report different filesystems; a same-volume run fails rather than claiming cross-volume coverage. It checks the complete bytes and absence of publication siblings, then removes only its two newly created directories. No application database is modified.

Build the server first. Select a writable destination on another filesystem (for example H: temporary storage and E: destination on the recorded Windows host):

```powershell
dotnet run --project scripts/StoragePublicationVerification/StoragePublicationVerification.csproj -c Release -- E:/project_net/FSCStorage/bin/Release/net11.0/scp.filestorage.dll E:/project_net/FSCStorage/bin
```

Keep the server assembly and its dependencies together. Run the check against a publication that is idle while the process has the assembly loaded. Run it on each target operating system to verify cross-volume behavior there.

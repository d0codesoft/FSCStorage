using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data.Repositories;

namespace SCP.StorageFSC.Services;

public sealed record StorageRecoverySnapshot(DateTime UpdatedUtc, long ReclaimedFiles, long ReclaimedBytes, int Failures);

public sealed class StorageRecoveryState
{
    private StorageRecoverySnapshot _snapshot = new(DateTime.UtcNow, 0, 0, 0);
    public StorageRecoverySnapshot Current => Volatile.Read(ref _snapshot);
    internal void Update(StorageRecoverySnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);
}

/// <summary>Reclaims interrupted staging and aged unregistered publication without deleting active content.</summary>
public sealed class StorageRecoveryService(IStorageCommitRepository storage, IMultipartUploadSessionRepository sessions,
    IMultipartUploadPartRepository parts, MultipartUploadExpirationService expiration, ApplicationPaths paths,
    StorageRecoveryState state, ILogger<StorageRecoveryService> logger)
{
    private static readonly TimeSpan PublicationGrace = TimeSpan.FromHours(24);

    public async Task<StorageRecoverySnapshot> RecoverAsync(bool startup, CancellationToken cancellationToken)
    {
        long reclaimedFiles = 0, reclaimedBytes = 0;
        var failures = 0;
        if (startup)
        {
            // Called before hosted workers/listeners start: none of these stages can be active.
            foreach (var folder in new[] { "http-staging", "staging" })
            {
                var directory = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath, folder);
                if (!Directory.Exists(directory)) continue;
                foreach (var file in Directory.EnumerateFiles(directory))
                    if (IsOwnedStageName(Path.GetFileName(file))) Reclaim(file, paths.TempPath);
            }
            if (Directory.Exists(paths.DataPath))
                foreach (var file in Directory.EnumerateFiles(paths.DataPath, ".tmp_*", SearchOption.TopDirectoryOnly))
                    if (Guid.TryParseExact(Path.GetFileName(file).AsSpan(5), "N", out _)) Reclaim(file, paths.DataPath);
            if (Directory.Exists(paths.TempPath))
                foreach (var file in Directory.EnumerateFiles(paths.TempPath, "*.merged", SearchOption.TopDirectoryOnly))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) Reclaim(file, paths.TempPath);
            await ReclaimUnregisteredPartsAsync();
        }
        if (!await expiration.ExpireAsync(DateTime.UtcNow, cancellationToken)) failures++;
        var registered = await storage.GetAllStoredAsync(cancellationToken);
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var knownPaths = new HashSet<string>(comparison);
        foreach (var stored in registered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var fullPath = FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, stored.PhysicalPath);
                knownPaths.Add(fullPath);
                if (stored.ReferenceCount <= 0)
                {
                    var bytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
                    if (await StorageObjectRemoval.TryRemoveAsync(stored, storage, paths, logger, cancellationToken))
                    { reclaimedFiles++; reclaimedBytes += bytes; }
                    else if (File.Exists(fullPath)) failures++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { failures++; logger.LogWarning(ex, "Registered storage cleanup requires another recovery pass."); }
        }
        var cutoffUtc = DateTime.UtcNow - PublicationGrace;
        if (Directory.Exists(paths.DataPath))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var file in Directory.EnumerateFiles(paths.DataPath, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (startup && IsPublicationSibling(Path.GetFileName(file)) && !knownPaths.Contains(Path.GetFullPath(file)))
                { Reclaim(file, paths.DataPath); continue; }
                if (knownPaths.Contains(Path.GetFullPath(file)) || File.GetLastWriteTimeUtc(file) > cutoffUtc || !TryGetManagedHash(file, out var sha256)) continue;
                using var gate = await StorageContentSynchronization.AcquireAsync(sha256!, cancellationToken);
                // A current publication may have committed after the initial catalog snapshot.
                var current = await storage.FindBySha256Async(sha256!, cancellationToken);
                if (current is not null && comparison.Equals(FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, current.PhysicalPath), Path.GetFullPath(file))) continue;
                Reclaim(file, paths.DataPath);
            }
        }
        var summary = new StorageRecoverySnapshot(DateTime.UtcNow, reclaimedFiles, reclaimedBytes, failures);
        state.Update(summary);
        logger.LogInformation("Storage recovery completed. Startup={Startup}, ReclaimedFiles={ReclaimedFiles}, ReclaimedBytes={ReclaimedBytes}, Failures={Failures}",
            startup, reclaimedFiles, reclaimedBytes, failures);
        return summary;

        void Reclaim(string path, string root)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var safe = FileStoragePathBuilder.ResolveUnderRoot(root, Path.GetRelativePath(root, path));
                if (!File.Exists(safe)) return;
                var bytes = new FileInfo(safe).Length;
                File.Delete(safe);
                StorageTransferMetrics.RecordReclaimed(bytes);
                reclaimedFiles++; reclaimedBytes += bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { failures++; logger.LogWarning(ex, "An interrupted storage artifact could not be reclaimed."); }
        }

        async Task ReclaimUnregisteredPartsAsync()
        {
            foreach (var status in new[] { MultipartUploadStatus.Created, MultipartUploadStatus.Uploading, MultipartUploadStatus.Completing, MultipartUploadStatus.Failed })
                foreach (var candidate in await sessions.GetByStatusAsync(status, cancellationToken))
                {
                    using var sessionGate = await MultipartUploadSynchronization.AcquireAsync(candidate.UploadId, cancellationToken);
                    var directory = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath, Path.Combine(candidate.TenantId.ToString("N"), candidate.UploadId.ToString("N")));
                    if (!Directory.Exists(directory)) continue;
                    var referenced = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                    try
                    {
                        foreach (var part in await parts.GetBySessionIdAsync(candidate.Id, cancellationToken))
                            referenced.Add(FileStoragePathBuilder.ResolveUnderRoot(directory, part.StorageKey, allowRooted: true));
                        foreach (var path in Directory.EnumerateFiles(directory, "part-*.bin"))
                            if (!referenced.Contains(Path.GetFullPath(path))) Reclaim(path, paths.TempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    { failures++; logger.LogWarning(ex, "Unregistered multipart versions await a safe recovery pass."); }
                }
        }
    }

    private static bool IsOwnedStageName(string name) =>
        (name.EndsWith(".stage", StringComparison.Ordinal) || name.EndsWith(".upload", StringComparison.Ordinal)) &&
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);

    private static bool IsPublicationSibling(string name) => name.StartsWith(".publish-", StringComparison.Ordinal) &&
        name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(9, name.Length - 13), "N", out _);

    private bool TryGetManagedHash(string file, out string? hash)
    {
        hash = null;
        var relative = Path.GetRelativePath(paths.DataPath, file).Replace('\\', '/').Split('/');
        if (relative.Length != 3 || relative[0].Length != 2 || relative[1].Length != 2 || relative[2].Length < 64) return false;
        var name = relative[2];
        if (name.Length > 64 && name[64] != '.' || !name.AsSpan(0, 64).ToString().All(Uri.IsHexDigit)) return false;
        hash = name[..64];
        return relative[0].Equals(hash[..2], StringComparison.OrdinalIgnoreCase) && relative[1].Equals(hash.Substring(2, 2), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class StorageRecoveryBackgroundService(IServiceScopeFactory scopes, SystemSettingsRuntimeOptions options,
    StorageRecoveryState state, ILogger<StorageRecoveryBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!options.Cleanup.Enabled) continue;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<StorageRecoveryService>().RecoverAsync(startup: false, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    state.Update(state.Current with { UpdatedUtc = DateTime.UtcNow, Failures = 1 });
                    logger.LogError(ex, "Storage recovery failed; diagnostics remain degraded until a successful recovery pass.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}

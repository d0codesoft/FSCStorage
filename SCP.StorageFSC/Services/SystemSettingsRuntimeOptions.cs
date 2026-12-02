// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;
using scp.filestorage.Services;

namespace SCP.StorageFSC.Services
{
    /// <summary>Publishes multipart and cleanup options to runtime consumers through a shared snapshot.</summary>
    public sealed class SystemSettingsRuntimeOptions
    {
        /// <summary>Reference to the currently published runtime options and revision.</summary>
        private RuntimeSnapshot _snapshot = new(new(), new(), -1);

        /// <summary>Gets the persisted revision associated with the current snapshot.</summary>
        public long AppliedRevision => Volatile.Read(ref _snapshot).Revision;

        /// <summary>Atomically replaces multipart and cleanup options along with their applied revision.</summary>
        /// <param name="multipart">Multipart limits to publish.</param>
        /// <param name="cleanup">Cleanup scheduling and retention options to publish.</param>
        /// <param name="revision">Persisted revision associated with the options.</param>
        internal void Publish(MultipartSettingOptions multipart, FileStorageCleanupOptions cleanup, long revision)
        {
            Volatile.Write(ref _snapshot, new(multipart, cleanup, revision));
        }

        /// <summary>Gets the multipart options from the current snapshot.</summary>
        public MultipartSettingOptions Multipart => Volatile.Read(ref _snapshot).Multipart;

        /// <summary>Gets the cleanup options from the current snapshot.</summary>
        public FileStorageCleanupOptions Cleanup => Volatile.Read(ref _snapshot).Cleanup;

        /// <summary>Replaces the multipart options while preserving the concurrent snapshot's cleanup settings and revision.</summary>
        /// <param name="options">Replacement multipart options.</param>
        public void UpdateMultipart(MultipartSettingOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            RuntimeSnapshot previous;
            do
            {
                previous = Volatile.Read(ref _snapshot);
            } while (Interlocked.CompareExchange(ref _snapshot, previous with { Multipart = options }, previous) != previous);
        }

        /// <summary>Replaces the cleanup options while preserving the concurrent snapshot's multipart settings and revision.</summary>
        /// <param name="options">Replacement cleanup options.</param>
        public void UpdateCleanup(FileStorageCleanupOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            RuntimeSnapshot previous;
            do
            {
                previous = Volatile.Read(ref _snapshot);
            } while (Interlocked.CompareExchange(ref _snapshot, previous with { Cleanup = options }, previous) != previous);
        }

        /// <summary>Groups the settings values replaced atomically by the runtime options store.</summary>
        /// <param name="Multipart">Active multipart limits.</param>
        /// <param name="Cleanup">Active cleanup scheduling and retention options.</param>
        /// <param name="Revision">Applied persisted revision, or minus one before publication.</param>
        private sealed record RuntimeSnapshot(MultipartSettingOptions Multipart, FileStorageCleanupOptions Cleanup, long Revision);
    }
}

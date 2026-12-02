using scp.filestorage.Data.Dto;
using scp.filestorage.Services;

namespace SCP.StorageFSC.Services
{
    public sealed class SystemSettingsRuntimeOptions
    {
        private RuntimeSnapshot _snapshot = new(new(), new(), -1);

        public long AppliedRevision => Volatile.Read(ref _snapshot).Revision;

        internal void Publish(MultipartSettingOptions multipart, FileStorageCleanupOptions cleanup, long revision)
        {
            Volatile.Write(ref _snapshot, new(multipart, cleanup, revision));
        }

        public MultipartSettingOptions Multipart => Volatile.Read(ref _snapshot).Multipart;

        public FileStorageCleanupOptions Cleanup => Volatile.Read(ref _snapshot).Cleanup;

        public void UpdateMultipart(MultipartSettingOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            RuntimeSnapshot previous;
            do
            {
                previous = Volatile.Read(ref _snapshot);
            } while (Interlocked.CompareExchange(ref _snapshot, previous with { Multipart = options }, previous) != previous);
        }

        public void UpdateCleanup(FileStorageCleanupOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            RuntimeSnapshot previous;
            do
            {
                previous = Volatile.Read(ref _snapshot);
            } while (Interlocked.CompareExchange(ref _snapshot, previous with { Cleanup = options }, previous) != previous);
        }

        private sealed record RuntimeSnapshot(MultipartSettingOptions Multipart, FileStorageCleanupOptions Cleanup, long Revision);
    }
}

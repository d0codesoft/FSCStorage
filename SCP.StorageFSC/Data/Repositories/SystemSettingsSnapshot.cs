using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories;

public sealed record SystemSettingsSnapshot(long Revision, IReadOnlyList<SystemSetting> Settings);

public sealed class SettingsRevisionConflictException : Exception
{
    public SettingsRevisionConflictException() : base("Settings changed since they were loaded. Load the current revision before saving.") { }
}

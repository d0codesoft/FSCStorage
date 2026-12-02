namespace SCP.StorageFSC.Data;

/// <summary>A storage business-authorization failure, distinct from filesystem access denial.</summary>
public sealed class StorageTenantUnavailableException(string message = "The target tenant is missing or inactive.") : UnauthorizedAccessException(message) { }

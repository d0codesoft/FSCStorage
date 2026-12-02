// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data;

/// <summary>Reports that the tenant association needed for a storage operation is unavailable or unauthorized.</summary>
/// <param name="message">Reason the tenant cannot be used. Defaults to a message indicating that it is missing or inactive.</param>
public sealed class StorageTenantUnavailableException(string message = "The target tenant is missing or inactive.") : UnauthorizedAccessException(message) { }

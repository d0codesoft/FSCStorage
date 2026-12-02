// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.InterfacesService;

namespace SCP.StorageFSC.Services;

/// <summary>Periodically retries publication of the latest persisted runtime settings.</summary>
/// <param name="scopes">Factory for scopes resolving the settings service.</param>
/// <param name="logger">Logger for reconciliation failures.</param>
public sealed class FileTransferSettingsReconciliationService(IServiceScopeFactory scopes,
    ILogger<FileTransferSettingsReconciliationService> logger) : BackgroundService
{
    /// <summary>Reconciles persisted runtime settings immediately and on a five-second timer until shutdown.</summary>
    /// <param name="stoppingToken">Token that signals application shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ISystemSettingsService>().ReconcileRuntimeSettingsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Runtime settings reconciliation failed; the next scheduled pass will retry."); }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}

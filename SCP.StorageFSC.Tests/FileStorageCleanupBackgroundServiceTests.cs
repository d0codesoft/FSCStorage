// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Services;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises cancellation and scheduling of the periodic file storage cleanup worker.
/// </summary>
public sealed class FileStorageCleanupBackgroundServiceTests
{
    /// <summary>
    /// Verifies that disabled cleanup with a zero interval schedules a positive delay that can be canceled.
    /// </summary>
    [Fact]
    public async Task DisabledCleanup_ZeroIntervalUsesCancellablePositiveWakeWithoutBusyLoop()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTransferTimeProvider();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var options = new SystemSettingsRuntimeOptions();
        options.UpdateCleanup(new() { Enabled = false, InitialDelay = TimeSpan.Zero, Interval = TimeSpan.Zero });
        using var worker = new FileStorageCleanupBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(), options,
            NullLogger<FileStorageCleanupBackgroundService>.Instance, clock);
        await worker.StartAsync(ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
        await WaitUntilAsync(() => clock.CreatedTimers == 1, ct);
        Assert.False(worker.ExecuteTask!.IsCompleted);
        for (var update = 0; update < 1000; update++)
            options.UpdateCleanup(new() { Enabled = false, InitialDelay = TimeSpan.Zero, Interval = TimeSpan.Zero });
        Assert.Equal(1, clock.CreatedTimers);
        await worker.StopAsync(ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(0, clock.LiveTimers);
        Assert.False(worker.ExecuteTask.IsFaulted);
    }

    /// <summary>
    /// Waits for the cleanup worker to reach the observed state, with a two-second deadline.
    /// </summary>
    /// <param name="condition">Condition that signals completion of the relevant worker step.</param>
    /// <param name="ct">Token used to cancel the wait.</param>
    /// <exception cref="TimeoutException">When the condition remains false at the deadline.</exception>
    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("The cleanup worker did not schedule its bounded wake.");
            await Task.Delay(1, ct);
        }
    }

    /// <summary>
    /// Verifies that stopping during a scheduled delay completes the worker cleanly.
    /// </summary>
    [Fact]
    public async Task StopAsync_WhenWaitingForInterval_CompletesWithoutCanceledTask()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var serviceProvider = new ServiceCollection().BuildServiceProvider();
        var runtimeOptions = new SystemSettingsRuntimeOptions();
        runtimeOptions.UpdateCleanup(new FileStorageCleanupOptions
        {
            Enabled = false,
            InitialDelay = TimeSpan.Zero,
            Interval = TimeSpan.FromDays(1)
        });

        using var service = new FileStorageCleanupBackgroundService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            runtimeOptions,
            NullLogger<FileStorageCleanupBackgroundService>.Instance);

        await service.StartAsync(cancellationToken);
        await Task.Delay(50, cancellationToken);
        await service.StopAsync(cancellationToken);

        Assert.False(service.ExecuteTask?.IsFaulted);
        Assert.False(service.ExecuteTask?.IsCanceled);
    }
}

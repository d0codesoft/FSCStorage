// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using scp.filestorage.Common;
using SCP.StorageFSC.Services;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises isolation between successful service operations and exceptions thrown by telemetry listeners.
/// </summary>
[Collection("Storage metrics")]
public sealed class TelemetryFailureIsolationTests
{
    /// <summary>
    /// Verifies that a failing listener cannot interrupt bandwidth scheduling or strand a prepaid reservation.
    /// </summary>
    [Fact]
    public async Task ThrowingThrottleListener_DoesNotEscapeSchedulerOrLeakPrepaidReservations()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000, clock);
        using var listener = ThrowingListener("FSCStorage.FileTransfer", "fsc.transfer.throttle.duration");
        using (var initial = await limiter.ReserveUploadAsync(100, TestContext.Current.CancellationToken)) initial.Complete(100);
        for (var index = 0; index < 3; index++)
        {
            var waiting = limiter.ReserveUploadAsync(100, TestContext.Current.CancellationToken).AsTask();
            clock.Advance(TimeSpan.FromMilliseconds(100));
            using var grant = await waiting;
            grant.Complete(grant.GrantedBytes);
            _ = limiter.GetSnapshot();
        }
        var snapshot = limiter.GetSnapshot().Upload;
        Assert.Equal(400, snapshot.ConsumedBytes);
        Assert.Equal(0, snapshot.OutstandingReservations);
        Assert.Equal(0, snapshot.WaitingOperations);
        Assert.Equal(2, clock.CreatedTimers);
    }

    /// <summary>
    /// Verifies that storage stages content and exposes diagnostic state even when its telemetry listener throws.
    /// </summary>
    [Fact]
    public async Task ThrowingStorageListener_DoesNotBreakSuccessfulStagingOrDiagnosticReads()
    {
        var root = Path.Combine(Path.GetTempPath(), "fsc-observer-fault-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var listener = ThrowingListener("FSCStorage.Storage", "fsc.storage.staging.duration");
            await using var staged = await StagedFile.CreateAsync(new MemoryStream("hello"u8.ToArray()), root, 100, 5, TestContext.Current.CancellationToken);
            var snapshot = StorageTransferMetrics.GetSnapshot();
            Assert.True(snapshot.StagedBytes >= 5);
            Assert.Equal(5, staged.Size);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Verifies that an HTTP metrics listener failure leaves a successful transfer response intact.
    /// </summary>
    [Fact]
    public async Task ThrowingHttpListener_DoesNotTurnSuccessfulResponseIntoAnException()
    {
        using var listener = ThrowingListener("FSCStorage.TransferHttp", "fsc.transfer.http.requests");
        var context = new DefaultHttpContext(); context.Request.Method = "POST"; context.Request.Path = "/api/files";
        await new TransferHttpMetricsMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        Assert.Equal(200, context.Response.StatusCode);
    }

    /// <summary>
    /// Starts a listener that throws when the selected instrument reports a measurement.
    /// </summary>
    /// <param name="meterName">Meter to observe.</param>
    /// <param name="instrumentName">Instrument selected within the meter.</param>
    /// <returns>Active listener, which the caller must dispose.</returns>
    private static MeterListener ThrowingListener(string meterName, string instrumentName)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observing) =>
        { if (instrument.Meter.Name == meterName && instrument.Name == instrumentName) observing.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => throw new InvalidOperationException("Injected diagnostic consumer fault."));
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => throw new InvalidOperationException("Injected diagnostic consumer fault."));
        listener.Start();
        return listener;
    }
}

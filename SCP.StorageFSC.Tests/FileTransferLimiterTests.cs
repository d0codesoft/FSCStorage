using SCP.StorageFSC.Services;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Tests;

public sealed class FileTransferLimiterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static FileTransferLimiter Create(ManualTransferTimeProvider clock, long rate = 1000, int uploads = 1, int downloads = 1) => new(uploads, downloads, rate, rate, clock);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Admission_AtCapacity_RejectsWithTypedDirection(bool upload)
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        await using var slot = upload ? await limiter.AcquireUploadSlotAsync(Token) : await limiter.AcquireDownloadSlotAsync(Token);
        var exception = await Assert.ThrowsAsync<TransferLimitExceededException>(async () =>
        {
            if (upload) await limiter.AcquireUploadSlotAsync(Token);
            else await limiter.AcquireDownloadSlotAsync(Token);
        });
        Assert.Equal(upload ? TransferDirection.Upload : TransferDirection.Download, exception.Direction);
        Assert.Null(exception.RetryAfter);
        Assert.Equal(1, upload ? limiter.GetSnapshot().Upload.ActiveTransfers : limiter.GetSnapshot().Download.ActiveTransfers);
    }

    [Fact]
    public async Task Admission_DirectionsAreIndependent()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        await using var upload = await limiter.AcquireUploadSlotAsync(Token);
        await using var download = await limiter.AcquireDownloadSlotAsync(Token);
        Assert.Equal(1, limiter.GetSnapshot().Upload.ActiveTransfers);
        Assert.Equal(1, limiter.GetSnapshot().Download.ActiveTransfers);
    }

    [Fact]
    public async Task Update_WhenConcurrencyUnchanged_PreservesActiveUploadSlots()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        await using var slot = await limiter.AcquireUploadSlotAsync(Token);
        limiter.Update(limiter.CurrentSettings);
        await Assert.ThrowsAsync<TransferLimitExceededException>(async () => await limiter.AcquireUploadSlotAsync(Token));
    }

    [Fact]
    public async Task Update_WhenConcurrencyDecreases_PreservesBothExistingSlots()
    {
        await using var limiter = new FileTransferLimiter(2, 1, 1000, 1000);
        await using var first = await limiter.AcquireUploadSlotAsync(Token);
        await using var second = await limiter.AcquireUploadSlotAsync(Token);
        limiter.Update(limiter.CurrentSettings with { MaxConcurrentUploads = 1 });
        await first.DisposeAsync();
        await Assert.ThrowsAsync<TransferLimitExceededException>(async () => await limiter.AcquireUploadSlotAsync(Token));
        await second.DisposeAsync();
        await using var replacement = await limiter.AcquireUploadSlotAsync(Token);
        Assert.Equal(1, limiter.GetSnapshot().Upload.ActiveTransfers);
    }

    [Fact]
    public async Task Update_WhenConcurrencyIncreases_AdmitsAdditionalSlot()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        await using var first = await limiter.AcquireUploadSlotAsync(Token);
        limiter.Update(limiter.CurrentSettings with { MaxConcurrentUploads = 2 });
        await using var second = await limiter.AcquireUploadSlotAsync(Token);
        Assert.Equal(2, limiter.GetSnapshot().Upload.ActiveTransfers);
    }

    [Fact]
    public async Task Lease_ConcurrentDisposal_ReleasesExactlyOnce()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        var slot = await limiter.AcquireUploadSlotAsync(Token);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(async () => await slot.DisposeAsync(), Token)));
        Assert.Equal(0, limiter.GetSnapshot().Upload.ActiveTransfers);
        Assert.Equal(1, limiter.GetSnapshot().Upload.Completed);
    }

    [Fact]
    public async Task Lease_RecordsExplicitFailureAndCancellation()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        var failed = (TransferLease)await limiter.AcquireUploadSlotAsync(Token);
        failed.SetOutcome(TransferOutcome.Failed);
        await failed.DisposeAsync();
        var cancelled = (TransferLease)await limiter.AcquireUploadSlotAsync(Token);
        cancelled.SetOutcome(TransferOutcome.Cancelled);
        await cancelled.DisposeAsync();
        Assert.Equal(1, limiter.GetSnapshot().Upload.Failed);
        Assert.Equal(1, limiter.GetSnapshot().Upload.Cancelled);
        Assert.Equal(0, limiter.GetSnapshot().Upload.Completed);
    }

    [Fact]
    public async Task Admission_CancelledToken_DoesNotAcquire()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await limiter.AcquireUploadSlotAsync(cancellation.Token));
        Assert.Equal(0, limiter.GetSnapshot().Upload.Admitted);
    }

    [Fact]
    public async Task UpdatesAndAdmission_Race_LeaveNoLostLeases()
    {
        await using var limiter = new FileTransferLimiter(3, 3, long.MaxValue, long.MaxValue);
        Parallel.For(0, 1000, index =>
        {
            limiter.Update(new(1 + index % 3, 3, long.MaxValue, long.MaxValue));
            try { ((TransferLease)limiter.AcquireUploadSlotAsync(Token).GetAwaiter().GetResult()).Dispose(); }
            catch (TransferLimitExceededException) { }
        });
        Assert.Equal(0, limiter.GetSnapshot().Upload.ActiveTransfers);
        Assert.Equal(limiter.GetSnapshot().Upload.Admitted, limiter.GetSnapshot().Upload.Completed);
    }

    [Fact]
    public async Task InitialGrant_IsBoundedByBurstAndQuantum()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var reservation = await limiter.ReserveUploadAsync(int.MaxValue, Token);
        Assert.Equal(100, reservation.GrantedBytes);
        Assert.Equal(100, limiter.GetSnapshot().Upload.OutstandingBytes);
        Assert.Equal(0, limiter.GetSnapshot().Download.GrantedBytes);
    }

    [Fact]
    public async Task ContinuousRefill_GrantsHalfBurstAfterFiftyMilliseconds()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using (var first = await limiter.ReserveUploadAsync(100, Token)) first.Complete(100);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        using var next = await limiter.ReserveUploadAsync(100, Token);
        Assert.Equal(50, next.GrantedBytes);
    }

    [Fact]
    public async Task Cancellation_RemovesWaitingOperationAndLeavesBudgetUnchanged()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var grant = await limiter.ReserveUploadAsync(100, Token);
        using var cancellation = new CancellationTokenSource();
        var pending = limiter.ReserveUploadAsync(100, cancellation.Token).AsTask();
        Assert.Equal(1, limiter.GetSnapshot().Upload.WaitingOperations);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(0, limiter.GetSnapshot().Upload.WaitingOperations);
        Assert.Equal(100, limiter.GetSnapshot().Upload.GrantedBytes);
    }

    [Fact]
    public async Task WaitingOperations_AreServedInFifoOrder()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var initial = await limiter.ReserveUploadAsync(100, Token);
        var first = limiter.ReserveUploadAsync(100, Token).AsTask();
        var second = limiter.ReserveUploadAsync(100, Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(first.IsCompletedSuccessfully);
        Assert.False(second.IsCompleted);
        using var firstGrant = await first;
        clock.Advance(TimeSpan.FromMilliseconds(100));
        using var secondGrant = await second;
        Assert.Equal(100, secondGrant.GrantedBytes);
    }

    [Fact]
    public async Task CancellationRacingRegistration_LeavesNoWaitersOrReservations()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1, 1);
        using var initial = await limiter.ReserveUploadAsync(1, Token);
        await Task.WhenAll(Enumerable.Range(0, 1000).Select(async _ =>
        {
            using var cancellation = new CancellationTokenSource();
            var cancel = Task.Run(cancellation.Cancel, Token);
            try
            {
                using var reservation = await limiter.ReserveUploadAsync(1, cancellation.Token);
            }
            catch (OperationCanceledException) { }
            await cancel;
        }));
        Assert.Equal(0, limiter.GetSnapshot().Upload.WaitingOperations);
        Assert.Equal(1, limiter.GetSnapshot().Upload.OutstandingReservations);
    }

    [Fact]
    public async Task NoOpAndRepeatedUpdates_DoNotCreateBandwidthOrTimers()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        await using var slot = await limiter.AcquireUploadSlotAsync(Token);
        using var grant = await limiter.ReserveUploadAsync(100, Token);
        var pending = limiter.ReserveUploadAsync(100, Token).AsTask();
        for (var index = 0; index < 1000; index++) limiter.Update(new(1, 1, index % 2 == 0 ? 1000 : 2000, 1000));
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, limiter.GetSnapshot().Upload.ActiveTransfers);
        Assert.Equal(100, limiter.GetSnapshot().Upload.GrantedBytes);
        Assert.Equal(2, clock.CreatedTimers);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        using var next = await pending;
    }

    [Fact]
    public async Task RateIncrease_AffectsExistingWaiterWithoutFreshBucket()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock, 100);
        using var initial = await limiter.ReserveUploadAsync(10, Token);
        var pending = limiter.ReserveUploadAsync(10, Token).AsTask();
        limiter.Update(new(1, 1, 1000, 100));
        Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        using var grant = await pending;
        Assert.Equal(10, grant.GrantedBytes);
    }

    [Fact]
    public async Task RateDecrease_ClampsCapacityAndExistingWaiterQuantum()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var initial = await limiter.ReserveUploadAsync(100, Token);
        var pending = limiter.ReserveUploadAsync(100, Token).AsTask();
        limiter.Update(new(1, 1, 100, 1000));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        using var grant = await pending;
        Assert.Equal(10, grant.GrantedBytes);
        Assert.Equal(10, limiter.GetSnapshot().Upload.BurstCapacityBytes);
    }

    [Fact]
    public async Task RateUpdate_AccountsElapsedTimeAtPreviousRate()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var initial = await limiter.ReserveUploadAsync(100, Token);
        var pending = limiter.ReserveUploadAsync(100, Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(50));
        limiter.Update(new(1, 1, 2000, 1000));
        using var grant = await pending;
        Assert.Equal(50, grant.GrantedBytes);
    }

    [Fact]
    public async Task ConstantRate_GrossGrantsObeyBurstPlusElapsedRateEnvelope()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using (var initial = await limiter.ReserveUploadAsync(100, Token)) initial.Complete(100);
        for (var index = 1; index <= 100; index++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            using var grant = await limiter.ReserveUploadAsync(100, Token);
            grant.Complete(grant.GrantedBytes);
            Assert.Equal(100 + index * 10, limiter.GetSnapshot().Upload.GrantedBytes);
        }
    }

    [Fact]
    public async Task RandomRateChanges_GrossGrantsStayWithinIntegratedBudget()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        var random = new Random(4139);
        decimal budget = 100;
        using (var initial = await limiter.ReserveUploadAsync(100, Token)) initial.Complete(100);
        for (var index = 0; index < 1000; index++)
        {
            var rate = random.Next(100, 10001);
            limiter.Update(new(1, 1, rate, 1000));
            clock.Advance(TimeSpan.FromMilliseconds(10));
            budget += rate / 100m;
            using var grant = await limiter.ReserveUploadAsync(65536, Token);
            grant.Complete(grant.GrantedBytes);
            Assert.True(limiter.GetSnapshot().Upload.GrantedBytes <= budget);
        }
        Assert.Equal(2, clock.CreatedTimers);
        Assert.Equal(0, limiter.GetSnapshot().Upload.WaitingOperations);
        Assert.Equal(0, limiter.GetSnapshot().Upload.OutstandingReservations);
    }

    [Fact]
    public async Task OutstandingGrant_DoesNotHoldFifoHeadWhileClientIsStalled()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var stalled = await limiter.ReserveUploadAsync(100, Token);
        var other = limiter.ReserveUploadAsync(100, Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        using var active = await other;
        active.Complete(100);
        Assert.Equal(1, limiter.GetSnapshot().Upload.OutstandingReservations);
        Assert.Equal(100, limiter.GetSnapshot().Upload.ConsumedBytes);
    }

    [Fact]
    public async Task ExistingWaitMethods_SplitLargeRequestsAndShareReservationBudget()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        var pending = limiter.WaitUploadSpeedAsync(250, Token).AsTask();
        Assert.Equal(100, limiter.GetSnapshot().Upload.GrantedBytes);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await Task.Yield();
        // Continuations can queue the next chunk after the clock advance; wait for that explicit state.
        await WaitUntilAsync(() => limiter.GetSnapshot().Upload.GrantedBytes == 200);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        await pending;
        Assert.Equal(250, limiter.GetSnapshot().Upload.ConsumedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Upload.OutstandingReservations);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var index = 0; index < 10000 && !condition(); index++) await Task.Yield();
        Assert.True(condition());
    }

    [Fact]
    public async Task PartialAndStaleCompletion_ChargesUnusedWithoutManufacturingCredits()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var old = await limiter.ReserveUploadAsync(100, Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        using var newer = await limiter.ReserveUploadAsync(100, Token);
        newer.Complete(100);
        limiter.Update(new(1, 1, 2000, 1000));
        old.Complete(25);
        var pending = limiter.ReserveUploadAsync(100, Token).AsTask();
        Assert.False(pending.IsCompleted);
        Assert.Equal(200, limiter.GetSnapshot().Upload.GrantedBytes);
        Assert.Equal(125, limiter.GetSnapshot().Upload.ConsumedBytes);
        Assert.Equal(75, limiter.GetSnapshot().Upload.UnusedChargedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Upload.OutstandingReservations);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        using var last = await pending;
    }

    [Fact]
    public async Task Reservation_ConcurrentCompletion_IsAccountedOnce()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        var grant = await limiter.ReserveUploadAsync(100, Token);
        Parallel.For(0, 100, _ => grant.Complete(20));
        Assert.Equal(20, limiter.GetSnapshot().Upload.ConsumedBytes);
        Assert.Equal(80, limiter.GetSnapshot().Upload.UnusedChargedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Upload.OutstandingBytes);
    }

    [Fact]
    public async Task VeryLowRate_UsesSingleByteGrantsWithoutDeadlock()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock, 1);
        using var initial = await limiter.ReserveUploadAsync(65536, Token);
        Assert.Equal(1, initial.GrantedBytes);
        var pending = limiter.ReserveUploadAsync(65536, Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        using var grant = await pending;
        Assert.Equal(1, grant.GrantedBytes);
    }

    [Fact]
    public async Task MaximumRateAndLongIdle_DoNotOverflow()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock, long.MaxValue);
        using var first = await limiter.ReserveUploadAsync(int.MaxValue, Token);
        Assert.Equal(65536, first.GrantedBytes);
        clock.Advance(TimeSpan.FromDays(1000));
        using var next = await limiter.ReserveUploadAsync(int.MaxValue, Token);
        Assert.Equal(65536, next.GrantedBytes);
        Assert.Equal(922337203685477580, limiter.GetSnapshot().Upload.BurstCapacityBytes);
    }

    [Fact]
    public async Task OutstandingGrants_AreBoundedAndStalledGrantDoesNotBlockOthers()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock, long.MaxValue);
        var grants = new List<BandwidthReservation>();
        for (var index = 0; index < 1024; index++) grants.Add(await limiter.ReserveUploadAsync(65536, Token));
        var pending = limiter.ReserveUploadAsync(65536, Token).AsTask();
        Assert.False(pending.IsCompleted);
        Assert.Equal(67108864, limiter.GetSnapshot().Upload.OutstandingBytes);
        grants[0].Complete(65536);
        using var released = await pending;
        foreach (var grant in grants) grant.Dispose();
        Assert.Equal(1, limiter.GetSnapshot().Upload.OutstandingReservations);
    }

    [Fact]
    public async Task BandwidthQueue_HasExplicitBound()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock, 1);
        using var initial = await limiter.ReserveUploadAsync(1, Token);
        using var cancellation = new CancellationTokenSource();
        var waiting = Enumerable.Range(0, 4096).Select(_ => limiter.ReserveUploadAsync(1, cancellation.Token).AsTask()).ToArray();
        var exception = await Assert.ThrowsAsync<TransferLimitExceededException>(async () => await limiter.ReserveUploadAsync(1, Token));
        Assert.Equal("bandwidth_queue", exception.Reason);
        cancellation.Cancel();
        foreach (var task in waiting) await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await task);
        Assert.Equal(0, limiter.GetSnapshot().Upload.WaitingOperations);
    }

    [Fact]
    public async Task Shutdown_CompletesWaitersAndDisposesOnlyTwoTimers()
    {
        var clock = new ManualTransferTimeProvider();
        var limiter = Create(clock);
        using var initial = await limiter.ReserveUploadAsync(100, Token);
        var pending = limiter.ReserveUploadAsync(1, Token).AsTask();
        await limiter.DisposeAsync();
        await limiter.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pending);
        Assert.Equal(0, clock.LiveTimers);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await limiter.ReserveUploadAsync(1, Token));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await limiter.AcquireUploadSlotAsync(Token));
        initial.Dispose();
        Assert.Equal(0, limiter.GetSnapshot().Upload.OutstandingReservations);
    }

    [Fact]
    public async Task MeterCallbacks_CanReadSnapshotFromAnotherThreadWithoutDeadlock()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = Create(clock);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observing) =>
        {
            if (instrument.Meter.Name == "FSCStorage.FileTransfer" && instrument.Name == "fsc.transfer.throttle.duration")
                observing.EnableMeasurementEvents(instrument);
        };
        var callbacksObserved = 0;
        var blockedCallbacks = 0;
        var snapshots = new System.Collections.Concurrent.ConcurrentBag<Task<FileTransferSnapshot>>();
        listener.SetMeasurementEventCallback<double>((_, _, _, _) =>
        {
            Interlocked.Increment(ref callbacksObserved);
            var snapshot = Task.Run(limiter.GetSnapshot, Token);
            snapshots.Add(snapshot);
            if (!snapshot.Wait(TimeSpan.FromSeconds(2))) Interlocked.Increment(ref blockedCallbacks);
        });
        listener.Start();
        using var initial = await limiter.ReserveUploadAsync(100, Token);
        var waiting = limiter.ReserveUploadAsync(100, Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        using var granted = await waiting;
        limiter.FlushMeasurements();
        await Task.WhenAll(snapshots);
        Assert.True(callbacksObserved > 0);
        Assert.Equal(0, blockedCallbacks);
    }

    [Theory]
    [InlineData(0, 1, 1, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 1, 1, -1)]
    public async Task InvalidConfiguration_IsRejectedBeforeChangingState(int uploads, int downloads, long uploadRate, long downloadRate)
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        Assert.Throws<ArgumentOutOfRangeException>(() => limiter.Update(new(uploads, downloads, uploadRate, downloadRate)));
        Assert.Equal(new(1, 1, 1000, 1000), limiter.CurrentSettings);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileTransferLimiter(uploads, downloads, uploadRate, downloadRate));
    }
}

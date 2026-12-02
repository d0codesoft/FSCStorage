// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using scp.filestorage.webui.Models;
using scp.filestorage.webui.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises monitoring snapshot retrieval, refresh coordination, authenticated failures, and display conversions.
/// </summary>
public sealed class TransferMonitoringClientTests
{
    /// <summary>
    /// Verifies that the generated chart ticks remain in the UTC time domain.
    /// </summary>
    /// <param name="kind">Date-time kind of the input used to generate ticks.</param>
    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Unspecified)]
    public void ChartAxis_KeepsUtcDomainForGeneratedTicks(DateTimeKind kind)
    {
        // Radzen creates axis ticks without Kind from the UTC series' numeric domain.
        var tick = new DateTime(2026, 12, 2, 9, 22, 47, kind);
        Assert.Equal("09:22:47", TransferMonitoringDisplay.AxisUtc(tick));
    }

    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that one authenticated aggregate request retrieves the selected window and retains exact JSON counter values.
    /// </summary>
    /// <param name="window">Monitoring window used in the request.</param>
    [Theory]
    [InlineData(60)]
    [InlineData(300)]
    [InlineData(900)]
    public async Task AggregateGet_UsesOneAuthenticatedEndpointAndRetainsExactJsonCounters(int window)
    {
        var calls = 0;
        using var http = Http(new Handler((request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/ui-api/transfers", request.RequestUri!.AbsolutePath);
            Assert.Equal("?windowSeconds=" + window, request.RequestUri.Query);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("unit-test", request.Headers.Authorization?.Parameter);
            return Task.FromResult(Response(Snapshot()));
        }));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "unit-test");

        var result = await new TransferMonitoringClient(http).GetAsync(window, Token);

        Assert.Equal(1, calls);
        Assert.Equal("Process", result.Scope);
        Assert.Equal(DateTimeKind.Utc, result.UpdatedUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, result.SampledUtc!.Value.Kind);
        Assert.Equal(long.MaxValue, result.Upload.GrantedBytes);
        Assert.Equal(long.MaxValue, result.Upload.BandwidthLimit);
        Assert.Equal(3, result.Upload.ActiveTransfers);
        Assert.Equal(2, result.Upload.ConcurrencyLimit);
        Assert.Equal(0, result.Upload.AvailableSlots);
        Assert.Equal(1, result.Upload.ExcessTransfers);
        Assert.Equal(11, result.Configuration.PersistedRevision);
        Assert.Equal(10, result.Configuration.AppliedRevision);
        Assert.Equal("Pending", result.Configuration.Status);
        Assert.Equal(1, Assert.Single(result.History).UploadMiBPerSecond);
        Assert.Equal(2, Assert.Single(result.History).UploadLimitMiBPerSecond);
        Assert.Equal(4, result.Storage!.ActiveTemporaryFiles);
        Assert.Equal(8, result.Recovery!.ReclaimedBytes);
        Assert.Null(result.Integrity!.IsConsistent);
        Assert.Equal("Degraded", result.Health.Readiness);
        Assert.True(result.Health.DiagnosticsDegraded);
        Assert.True(result.Health.StorageWritable);
        Assert.Equal(3145728, result.Health.TemporaryStorageFreeBytes);
        Assert.Contains("ConfigurationPending", result.Health.ReasonCodes);
    }

    /// <summary>
    /// Verifies that the client validates the selected window before sending HTTP traffic.
    /// </summary>
    /// <param name="window">Unsupported monitoring window supplied to the client.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    [InlineData(3600)]
    public async Task UnsupportedWindow_IsRejectedBeforeAnyRequest(int window)
    {
        var calls = 0;
        using var http = Http(new Handler((_, _) => { calls++; return Task.FromResult(Response(Snapshot())); }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new TransferMonitoringClient(http).GetAsync(window, Token));
        Assert.Equal(0, calls);
    }

    /// <summary>
    /// Verifies that refreshing during an outstanding request is rejected without scheduling another request.
    /// </summary>
    [Fact]
    public async Task Refresh_RejectsOverlapRatherThanQueueingAnotherRequest()
    {
        var pendingResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var http = Http(new Handler((_, _) => { calls++; return pendingResponse.Task; }));
        var client = new TransferMonitoringClient(http);
        var view = new TransferMonitoringViewState();
        var first = view.RefreshAsync(client, Token);
        Assert.True(view.IsRefreshing);
        Assert.False(await view.RefreshAsync(client, Token));
        Assert.Equal(1, calls);
        pendingResponse.SetResult(Response(Snapshot()));
        Assert.True(await first);
        Assert.False(view.IsRefreshing);
        Assert.NotNull(view.Snapshot);
    }

    /// <summary>
    /// Verifies that a failed refresh keeps the last snapshot and that successful retrieval clears its error state.
    /// </summary>
    [Fact]
    public async Task FailedRefresh_PreservesLastSnapshotAndSuccessfulRetryClearsError()
    {
        var calls = 0;
        using var http = Http(new Handler((_, _) => Task.FromResult(++calls == 2
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Response(Snapshot() with { UpdatedUtc = new DateTime(2026, 12, 2, 12, calls, 0, DateTimeKind.Utc) }))));
        var view = new TransferMonitoringViewState();
        var client = new TransferMonitoringClient(http);
        Assert.True(await view.RefreshAsync(client, Token));
        var previous = view.Snapshot;
        Assert.False(await view.RefreshAsync(client, Token));
        Assert.Same(previous, view.Snapshot);
        Assert.NotNull(view.Error);
        Assert.True(await view.RefreshAsync(client, Token));
        Assert.Null(view.Error);
        Assert.NotEqual(previous!.UpdatedUtc, view.Snapshot!.UpdatedUtc);
        Assert.Equal(3, calls);
    }

    /// <summary>
    /// Verifies that an authentication or authorization failure displays the administrator requirement and omits sensitive response content.
    /// </summary>
    /// <param name="status">Status returned by the monitoring service.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AuthenticationFailure_ShowsAdminRequirementWithoutDisplayingResponseSecrets(HttpStatusCode status)
    {
        using var http = Http(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(status)
        { Content = new StringContent("private server detail") })));
        var view = new TransferMonitoringViewState();
        Assert.False(await view.RefreshAsync(new TransferMonitoringClient(http), Token));
        Assert.Contains("Administrator access", view.Error);
        Assert.DoesNotContain("private server detail", view.Error);
        Assert.Null(view.Snapshot);
    }

    /// <summary>
    /// Verifies that changing the window while a response is pending discards its stale data and loads the new window.
    /// </summary>
    [Fact]
    public async Task ChangedWindow_DiscardsAnOlderResponseThenFetchesTheNewWindow()
    {
        var pendingResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new List<string>();
        using var http = Http(new Handler((request, _) =>
        {
            windows.Add(request.RequestUri!.Query);
            return windows.Count == 1 ? pendingResponse.Task : Task.FromResult(Response(Snapshot()));
        }));
        var client = new TransferMonitoringClient(http);
        var view = new TransferMonitoringViewState();
        var first = view.RefreshAsync(client, Token);
        view.WindowSeconds = 900;
        pendingResponse.SetResult(Response(Snapshot()));
        Assert.False(await first);
        Assert.Null(view.Snapshot);
        Assert.True(await view.RefreshAsync(client, Token));
        Assert.Equal(900, view.SnapshotWindowSeconds);
        Assert.Equal(new[] { "?windowSeconds=60", "?windowSeconds=900" }, windows);
    }

    /// <summary>
    /// Verifies that canceling a refresh cancels its HTTP operation and prevents publishing the abandoned response.
    /// </summary>
    [Fact]
    public async Task Cancellation_StopsPendingHttpAndDoesNotPublishAnAbandonedResponse()
    {
        var pendingResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = Http(new Handler(async (_, ct) =>
        {
            try { return await pendingResponse.Task.WaitAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                requestCancelled.TrySetResult();
                throw;
            }
        }));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var view = new TransferMonitoringViewState();
        var pending = view.RefreshAsync(new TransferMonitoringClient(http), stop.Token);
        stop.Cancel();
        await requestCancelled.Task.WaitAsync(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Null(view.Snapshot);
        Assert.False(view.IsRefreshing);
        Assert.Null(view.Error);
    }

    /// <summary>
    /// Verifies that optional diagnostic sections and missing throughput samples remain unknown in the displayed snapshot.
    /// </summary>
    [Fact]
    public async Task OptionalOperationalSectionsAndUnsampledThroughput_RemainUnverified()
    {
        var source = Snapshot() with { SampledUtc = null, SampleIntervalSeconds = 0, History = [], Storage = null, Recovery = null, Integrity = null };
        using var http = Http(new Handler((_, _) => Task.FromResult(Response(source))));
        var result = await new TransferMonitoringClient(http).GetAsync(60, Token);
        Assert.False(result.HasMeasuredSample);
        Assert.Empty(result.History);
        Assert.Null(result.Storage);
        Assert.Null(result.Recovery);
        Assert.Null(result.Integrity);
    }

    /// <summary>
    /// Verifies that rate display uses binary mebibytes while canonical byte counts remain unchanged.
    /// </summary>
    /// <param name="bytesPerSecond">Measured rate in bytes per second.</param>
    /// <param name="expected">Expected displayed rate in mebibytes per second.</param>
    [Theory]
    [InlineData(524288d, 0.5d)]
    [InlineData(1310720d, 1.25d)]
    [InlineData(104857600d, 100d)]
    public void MeasuredRates_UseBinaryMiBWithoutChangingCanonicalByteCounts(double bytesPerSecond, double expected)
    {
        var direction = new TransferDirectionModel { MeasuredBytesPerSecond = bytesPerSecond, ConsumedBytes = long.MaxValue };
        Assert.Equal(expected, direction.MeasuredMiBPerSecond);
        Assert.Equal(long.MaxValue, direction.ConsumedBytes);
    }

    /// <summary>
    /// Creates the monitoring payload used to exercise client state and numeric precision.
    /// </summary>
    /// <returns>Fixture snapshot containing time, counters, and operational sections.</returns>
    private static TransferMonitoringSnapshotModel Snapshot() => new()
    {
        Scope = "Process", UpdatedUtc = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc),
        SampledUtc = new DateTime(2026, 12, 2, 11, 59, 59, DateTimeKind.Utc), SampleIntervalSeconds = 1,
        Configuration = new() { PersistedRevision = 11, AppliedRevision = 10, Status = "Pending" },
        Upload = new()
        {
            ActiveTransfers = 3, ConcurrencyLimit = 2, BandwidthLimit = long.MaxValue, BurstCapacityBytes = 52428,
            WaitingOperations = 4, OutstandingReservations = 5, OutstandingBytes = 6, GrantedBytes = long.MaxValue,
            ConsumedBytes = 7, UnusedChargedBytes = 8, Admitted = 9, Rejected = 10, Completed = 11, Failed = 12,
            Cancelled = 13, MeasuredBytesPerSecond = 524288, AvailableSlots = 0, ExcessTransfers = 1
        },
        Download = new() { BandwidthLimit = 10485760, AvailableSlots = 20 },
        History = [new() { TimestampUtc = new DateTime(2026, 12, 2, 11, 59, 59, DateTimeKind.Utc), UploadBytesPerSecond = 1048576, DownloadBytesPerSecond = 524288, UploadLimit = 2097152, DownloadLimit = 10485760 }],
        Storage = new() { ActiveTemporaryFiles = 4 }, Recovery = new() { ReclaimedBytes = 8 },
        Integrity = new() { CheckedUtc = null, IsConsistent = null },
        Health = new() { Liveness = "Healthy", Readiness = "Degraded", DiagnosticsDegraded = true,
            StorageWritable = true, TemporaryStorageFreeBytes = 3145728, ReasonCodes = ["ConfigurationPending"] }
    };
    /// <summary>
    /// Encodes the supplied snapshot as a successful monitoring response.
    /// </summary>
    /// <param name="value">Snapshot to serialize as the JSON response body.</param>
    /// <returns>HTTP 200 response carrying the supplied monitoring state.</returns>
    private static HttpResponseMessage Response(TransferMonitoringSnapshotModel value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    /// <summary>
    /// Creates an HTTP client for the fake monitoring endpoint.
    /// </summary>
    /// <param name="handler">Test handler that supplies HTTP responses.</param>
    /// <returns>Client configured to send relative requests to the fixture server address.</returns>
    private static HttpClient Http(HttpMessageHandler handler) => new(handler) { BaseAddress = new("https://example.test/") };
    /// <summary>
    /// Supplies test monitoring responses through a callback that can observe cancellation.
    /// </summary>
    /// <param name="send">Callback that handles a request and its cancellation token.</param>
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        /// <summary>
        /// Invokes the test's response callback for the outgoing request.
        /// </summary>
        /// <param name="request">Outgoing HTTP request supplied to the callback.</param>
        /// <param name="cancellationToken">Cancellation token forwarded to the callback.</param>
        /// <returns>HTTP response provided by the test callback.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}

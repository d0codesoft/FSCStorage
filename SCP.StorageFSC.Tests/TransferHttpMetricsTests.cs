// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.Services;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Defines the xUnit collection for tests that observe HTTP transfer measurements.
/// </summary>
[CollectionDefinition("HTTP transfer observability", DisableParallelization = true)]
public sealed class HttpTransferObservabilityCollection;

/// <summary>
/// Exercises metrics outcomes, bounded tag values, and HTTP route selection for transfer observations.
/// </summary>
[Collection("HTTP transfer observability")]
public sealed class TransferHttpMetricsTests
{
    /// <summary>
    /// Verifies that the observed measurement uses the expected operation and outcome labels while omitting request identity.
    /// </summary>
    /// <param name="method">Request HTTP method.</param>
    /// <param name="path">Request route.</param>
    /// <param name="status">Status reported by the downstream handler.</param>
    /// <param name="code">Error code returned for this case, if any.</param>
    /// <param name="operation">Expected transfer operation tag.</param>
    /// <param name="result">Expected transfer result tag.</param>
    /// <param name="reason">Expected transfer reason tag.</param>
    [Theory]
    [InlineData("POST", "/api/files", 429, "UploadConcurrencyLimitExceeded", "upload", "rejected", "concurrency")]
    [InlineData("PUT", "/api/multipart/0196a5c2-1a00-7000-8000-000000000101/parts/1", 413, "FileTooLarge", "part", "rejected", "size")]
    [InlineData("GET", "/api/files/0196a5c2-1a00-7000-8000-000000000101", 200, null, "download", "completed", "none")]
    [InlineData("POST", "/api/files", 403, "AccessDenied", "upload", "rejected", "authorization")]
    public async Task OutcomesAndTags_AreBoundedAndNeverIncludeRequestIdentity(string method, string path, int status,
        string? code, string operation, string result, string reason)
    {
        using var capture = new Capture();
        var context = new DefaultHttpContext(); context.Request.Method = method; context.Request.Path = path;
        context.Request.QueryString = new("?externalKey=private-document"); context.Request.Headers.Authorization = "Bearer test-secret";
        var middleware = new TransferHttpMetricsMiddleware(http =>
        {
            http.Response.StatusCode = status;
            if (code is not null) TransferHttpMetricsMiddleware.MarkError(http, code);
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context);
        var observed = Assert.Single(capture.Events);
        Assert.Equal(1, observed.Value);
        Assert.Equal(operation, observed.Tags["operation"]);
        Assert.Equal(result, observed.Tags["result"]);
        Assert.Equal(reason, observed.Tags["reason"]);
        Assert.Equal(4, observed.Tags.Count);
        Assert.DoesNotContain(observed.Tags.Values, value => value.Contains("0196", StringComparison.Ordinal) || value.Contains("secret", StringComparison.Ordinal) || value.Contains("private", StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies that a failed response body is not classified as a successful HTTP 200 transfer.
    /// </summary>
    [Fact]
    public async Task MidResponseFailure_IsNotRecordedAsCompleted200()
    {
        using var capture = new Capture();
        var context = new DefaultHttpContext(); context.Request.Path = "/api/files/0196a5c2-1a00-7000-8000-000000000101"; context.Request.Method = "GET";
        context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        var failures = new ExceptionHandlingMiddleware(_ => throw new IOException("Injected storage fault."), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await new TransferHttpMetricsMiddleware(failures.InvokeAsync).InvokeAsync(context);
        var observed = Assert.Single(capture.Events);
        Assert.Equal("failed", observed.Tags["result"]);
        Assert.Equal("storage", observed.Tags["reason"]);
    }

    /// <summary>
    /// Verifies that administrative and metadata requests outside transfer routes emit no transfer measurement.
    /// </summary>
    [Fact]
    public async Task OtherAdminAndMetadataRoutes_DoNotCreateTransferMeasurements()
    {
        using var capture = new Capture();
        foreach (var path in new[] { "/ui-api/transfers", "/health/ready", "/api/files", "/api/files/0196a5c2-1a00-7000-8000-000000000101/metadata" })
        {
            var context = new DefaultHttpContext(); context.Request.Method = "GET"; context.Request.Path = path;
            await new TransferHttpMetricsMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        }
        Assert.Empty(capture.Events);
    }

    /// <summary>
    /// Reports that response headers already went out before the transfer failure.
    /// </summary>
    private sealed class StartedResponse : HttpResponseFeature { /** <summary> Gets a value indicating that response headers have already been sent. </summary> */ public override bool HasStarted => true; }
    /// <summary>
    /// Owns the listener and keeps the HTTP transfer event values and tags available for assertions.
    /// </summary>
    private sealed class Capture : IDisposable
    {
        /// <summary>
        /// Listener owned by the capture fixture and limited to HTTP transfer request measurements.
        /// </summary>
        private readonly MeterListener _listener = new();
        /// <summary>
        /// Gets the observed measurement values and their stringified tags.
        /// </summary>
        internal ConcurrentQueue<(long Value, Dictionary<string, string> Tags)> Events { get; } = new();
        /// <summary>
        /// Starts a listener for HTTP transfer request measurements and records subsequent values and tags.
        /// </summary>
        internal Capture()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            { if (instrument.Meter.Name == "FSCStorage.TransferHttp" && instrument.Name == "fsc.transfer.http.requests") listener.EnableMeasurementEvents(instrument); };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => Events.Enqueue((value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value?.ToString() ?? ""))));
            _listener.Start();
        }
        /// <summary>
        /// Stops observing HTTP transfer measurements.
        /// </summary>
        public void Dispose() => _listener.Dispose();
    }
}

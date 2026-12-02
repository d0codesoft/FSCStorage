// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Services;

/// <summary>HTTP outcomes complement admission counters, including requests rejected before admission.</summary>
/// <param name="next">Next middleware in the request pipeline.</param>
public sealed class TransferHttpMetricsMiddleware(RequestDelegate next)
{
    /// <summary>Private request items key for the failure category selected by request handling.</summary>
    private static readonly object FailureKey = new();
    /// <summary>Meter publishing bounded-cardinality transfer HTTP observations.</summary>
    private static readonly Meter Meter = new("FSCStorage.TransferHttp", "1.0");
    /// <summary>Counter of classified transfer HTTP requests.</summary>
    private static readonly Counter<long> Requests = Meter.CreateCounter<long>("fsc.transfer.http.requests", "{request}");
    /// <summary>Histogram of classified transfer request durations in seconds.</summary>
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("fsc.transfer.http.duration", "s");
    /// <summary>Number of telemetry writes that raised listener errors.</summary>
    private static long _listenerFailures;
    /// <summary>Observable counter for exceptions raised by telemetry listeners.</summary>
    private static readonly ObservableCounter<long> ListenerFailures = Meter.CreateObservableCounter("fsc.transfer.http.telemetry.failures", () => Interlocked.Read(ref _listenerFailures));

    /// <summary>Associates an application failure category with the current request for later metrics.</summary>
    /// <param name="context">HTTP context carrying request-local state.</param>
    /// <param name="code">Failure category recorded by request handling.</param>
    internal static void MarkError(HttpContext context, string code) => context.Items[FailureKey] = code;

    /// <summary>Runs the next middleware and records outcome and elapsed time for classified transfer requests.</summary>
    /// <param name="context">HTTP context for the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        var operation = Classify(context.Request);
        if (operation is null) { await next(context); return; }
        var started = Stopwatch.GetTimestamp();
        try { await next(context); }
        finally
        {
            var code = context.Items.TryGetValue(FailureKey, out var value) ? value as string : null;
            var status = context.Response.StatusCode;
            var cancelled = code == "Cancelled" || code is null && (status == 499 || context.RequestAborted.IsCancellationRequested);
            var result = cancelled ? "cancelled" : status >= 500 || code is "StorageFailed" or "DatabaseFailed" ? "failed" : status >= 400 ? "rejected" : "completed";
            var reason = cancelled ? "cancelled" : code switch
            {
                "UploadConcurrencyLimitExceeded" or "DownloadConcurrencyLimitExceeded" => "concurrency",
                "UploadCapacityExceeded" or "DownloadCapacityExceeded" => "capacity",
                "AccessDenied" => "authorization",
                "ValidationError" or "InvalidRequest" => "validation",
                "FileTooLarge" => "size",
                "FileNotFound" => "not_found",
                "Conflict" or "DuplicateFile" => "conflict",
                "DatabaseFailed" => "database",
                "StorageFailed" => "storage",
                _ => status switch { 401 or 403 => "authorization", 413 => "size", 400 => "validation", 404 => "not_found", 409 => "conflict", 429 => "capacity", >= 500 => "storage", _ => "none" }
            };
            var tags = new TagList
            {
                { "direction", operation == "download" ? "download" : "upload" },
                { "operation", operation }, { "result", result }, { "reason", reason }
            };
            // The request pipeline and its business locks/leases have unwound before callbacks run.
            try { Requests.Add(1, tags); }
            catch (Exception) { Interlocked.Increment(ref _listenerFailures); }
            try { Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags); }
            catch (Exception) { Interlocked.Increment(ref _listenerFailures); }
        }
    }

    /// <summary>Maps recognized HTTP methods and transfer routes to operation categories.</summary>
    /// <param name="request">HTTP request to classify.</param>
    /// <returns>Transfer operation label, or null for unrelated routes.</returns>
    private static string? Classify(HttpRequest request)
    {
        var segments = request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is null || segments.Length < 2 || !segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)) return null;
        if (segments[1].Equals("files", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length == 2 && HttpMethods.IsPost(request.Method)) return "upload";
            if (segments.Length == 3 && HttpMethods.IsGet(request.Method) && Guid.TryParse(segments[2], out _)) return "download";
        }
        if (segments[1].Equals("multipart", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length == 3 && segments[2].Equals("part", StringComparison.OrdinalIgnoreCase) && HttpMethods.IsPost(request.Method)) return "part";
            if (segments.Length == 5 && Guid.TryParse(segments[2], out _) && segments[3].Equals("parts", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(segments[4], out _) && HttpMethods.IsPut(request.Method)) return "part";
        }
        return null;
    }
}

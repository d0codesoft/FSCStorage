// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using scp.filestorage.webui.Models;

namespace scp.filestorage.webui.Services;

/// <summary>Fetches aggregate transfer diagnostics for an administrator-selected time window.</summary>
/// <param name="http">Injected HTTP client used to invoke the monitoring endpoint.</param>
public sealed class TransferMonitoringClient(HttpClient http)
{
    /// <summary>Requests one transfer monitoring snapshot for a supported window.</summary>
    /// <param name="windowSeconds">Requested history length in seconds, one of 60, 300 or 900.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Latest transfer counters, diagnostics and history for the requested window.</returns>
    public async Task<TransferMonitoringSnapshotModel> GetAsync(int windowSeconds, CancellationToken cancellationToken = default)
    {
        ValidateWindow(windowSeconds);
        using var response = await http.GetAsync("ui-api/transfers?windowSeconds=" + windowSeconds.ToString(CultureInfo.InvariantCulture),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TransferMonitoringSnapshotModel>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned an empty transfer snapshot.");
    }

    /// <summary>Checks that the selected history window is supported by the monitoring endpoint.</summary>
    /// <param name="seconds">Candidate history length in seconds.</param>
    /// <exception cref="ArgumentOutOfRangeException">The requested window is neither 60, 300 nor 900 seconds.</exception>
    internal static void ValidateWindow(int seconds)
    {
        if (seconds is not (60 or 300 or 900)) throw new ArgumentOutOfRangeException(nameof(seconds));
    }
}

/// <summary>One aggregate request at a time; an interrupted refresh never replaces the last observed data.</summary>
public sealed class TransferMonitoringViewState
{
    /// <summary>Interlocked flag preventing concurrent requests through one view state instance.</summary>
    private int _refreshing;
    /// <summary>Selected history window in seconds, accessed through volatile operations.</summary>
    private int _windowSeconds = 60;
    /// <summary>Gets or sets the last successfully received aggregate transfer snapshot.</summary>
    public TransferMonitoringSnapshotModel? Snapshot { get; private set; }
    /// <summary>Gets or sets the history window associated with the last accepted snapshot, if available.</summary>
    public int? SnapshotWindowSeconds { get; private set; }
    /// <summary>Gets or sets the displayable message for the most recent refresh error, if any.</summary>
    public string? Error { get; private set; }
    /// <summary>Gets whether a monitoring request is currently in progress.</summary>
    public bool IsRefreshing => Volatile.Read(ref _refreshing) != 0;
    /// <summary>Gets the selected history window. Supported values are 60, 300 and 900 seconds.</summary>
    public int WindowSeconds
    {
        get => Volatile.Read(ref _windowSeconds);
        set { TransferMonitoringClient.ValidateWindow(value); Volatile.Write(ref _windowSeconds, value); }
    }

    /// <summary>Refreshes the selected window while retaining the last successful snapshot on failure or supersession.</summary>
    /// <param name="client">Monitoring client used to retrieve the selected snapshot.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>True when a new snapshot is accepted for the currently selected window.</returns>
    public async Task<bool> RefreshAsync(TransferMonitoringClient client, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return false;
        // Associate the reply with the selected window so older replies cannot replace newer selections.
        var window = WindowSeconds;
        try
        {
            var snapshot = await client.GetAsync(window, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (window != WindowSeconds) return false;
            Snapshot = snapshot;
            SnapshotWindowSeconds = window;
            Error = null;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HttpRequestException exception)
        {
            Error = exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "Administrator access is required to read transfer statistics."
                : "Transfer statistics are unavailable. The last response is preserved; refresh will retry.";
            return false;
        }
        catch (Exception)
        {
            Error = "The transfer statistics response could not be read. The last response is preserved; refresh will retry.";
            return false;
        }
        finally { Volatile.Write(ref _refreshing, 0); }
    }
}

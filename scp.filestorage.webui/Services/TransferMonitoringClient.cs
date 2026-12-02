using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using scp.filestorage.webui.Models;

namespace scp.filestorage.webui.Services;

public sealed class TransferMonitoringClient(HttpClient http)
{
    public async Task<TransferMonitoringSnapshotModel> GetAsync(int windowSeconds, CancellationToken cancellationToken = default)
    {
        ValidateWindow(windowSeconds);
        using var response = await http.GetAsync("ui-api/transfers?windowSeconds=" + windowSeconds.ToString(CultureInfo.InvariantCulture),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TransferMonitoringSnapshotModel>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned an empty transfer snapshot.");
    }

    internal static void ValidateWindow(int seconds)
    {
        if (seconds is not (60 or 300 or 900)) throw new ArgumentOutOfRangeException(nameof(seconds));
    }
}

/// <summary>One aggregate request at a time; an interrupted refresh never replaces the last observed data.</summary>
public sealed class TransferMonitoringViewState
{
    private int _refreshing;
    private int _windowSeconds = 60;
    public TransferMonitoringSnapshotModel? Snapshot { get; private set; }
    public int? SnapshotWindowSeconds { get; private set; }
    public string? Error { get; private set; }
    public bool IsRefreshing => Volatile.Read(ref _refreshing) != 0;
    public int WindowSeconds
    {
        get => Volatile.Read(ref _windowSeconds);
        set { TransferMonitoringClient.ValidateWindow(value); Volatile.Write(ref _windowSeconds, value); }
    }

    public async Task<bool> RefreshAsync(TransferMonitoringClient client, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return false;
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

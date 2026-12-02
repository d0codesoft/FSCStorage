using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

internal sealed class RuntimeCounterSession : IAsyncDisposable
{
    private readonly Process _collector;
    private readonly Task<string> _stdout;
    private readonly Task<string> _stderr;
    private readonly string _workspace;
    private readonly DateTime _startedUtc = DateTime.UtcNow;

    public RuntimeCounterSession(string executable, int serverProcessId, string workspace)
    {
        _workspace = workspace;
        var start = new ProcessStartInfo(Path.GetFullPath(executable))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "collect", "--process-id", serverProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--format", "json", "--output", Path.Combine(workspace, "runtime-counters.json"), "--refresh-interval", "1", "--counters", "System.Runtime" })
            start.ArgumentList.Add(argument);
        _collector = Process.Start(start) ?? throw new InvalidOperationException("Runtime counter collector failed to start.");
        _stdout = _collector.StandardOutput.ReadToEndAsync();
        _stderr = _collector.StandardError.ReadToEndAsync();
    }

    public async ValueTask DisposeAsync()
    {
        var forcedStop = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await _collector.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            forcedStop = true;
            _collector.Kill(entireProcessTree: true);
            await _collector.WaitForExitAsync();
        }
        await File.WriteAllTextAsync(Path.Combine(_workspace, "runtime-counters-stdout.log"), await _stdout);
        await File.WriteAllTextAsync(Path.Combine(_workspace, "runtime-counters-stderr.log"), await _stderr);
        var counterFile = Path.Combine(_workspace, "runtime-counters.json");
        if (File.Exists(counterFile) && !forcedStop)
        {
            var counters = JsonNode.Parse(await File.ReadAllTextAsync(counterFile))!.AsObject();
            if (counters["StartTime"] is { } startTime)
                counters["StartTime"] = DateTimeOffset.Parse(startTime.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture).UtcDateTime.ToString("O");
            foreach (var observation in counters["Events"]!.AsArray().OfType<JsonObject>())
                observation["timestamp"] = DateTimeOffset.Parse(observation["timestamp"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture).UtcDateTime.ToString("O");
            await File.WriteAllTextAsync(counterFile, counters.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        await File.WriteAllTextAsync(Path.Combine(_workspace, "runtime-counter-session.json"), JsonSerializer.Serialize(new
        {
            startedUtc = _startedUtc, endedUtc = DateTime.UtcNow, collectorExitCode = _collector.ExitCode,
            forcedStop, filePresent = File.Exists(Path.Combine(_workspace, "runtime-counters.json")),
            notes = "One-second System.Runtime observations for the first server process. A crash/restart ends this collection; it does not silently continue onto the new process. The underlying allocation instrument is cumulative, but dotnet-counters exports it as a normalized bytes-per-second series; follow each exported name/unit. It is not live heap or physical memory."
        }, new JsonSerializerOptions { WriteIndented = true }));
        _collector.Dispose();
    }
}

// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>Owns a dotnet-counters collection session for the initial verification server process.</summary>
internal sealed class RuntimeCounterSession : IAsyncDisposable
{
    /// <summary>Collector process attached to the verification server.</summary>
    private readonly Process _collector;
    /// <summary>Asynchronous drain of collector standard output.</summary>
    private readonly Task<string> _stdout;
    /// <summary>Asynchronous drain of collector standard error.</summary>
    private readonly Task<string> _stderr;
    /// <summary>Directory where the collector writes observations and diagnostic logs.</summary>
    private readonly string _workspace;
    /// <summary>UTC start timestamp recorded in the session report.</summary>
    private readonly DateTime _startedUtc = DateTime.UtcNow;

    /// <summary>Starts one-second System.Runtime counter collection and begins draining the collector logs.</summary>
    /// <param name="executable">Path to the dotnet-counters executable.</param>
    /// <param name="serverProcessId">Process identifier of the initial verification server.</param>
    /// <param name="workspace">Directory for the counter capture and diagnostic artifacts.</param>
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

    /// <summary>Waits up to ten seconds for collection to end, then records logs and session metadata. Normalizes timestamps in a capture produced without a forced stop.</summary>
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

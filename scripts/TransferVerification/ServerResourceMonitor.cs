// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics;

/// <summary>Samples the fixture server process and its temporary storage to record high-water marks.</summary>
internal sealed class ServerResourceMonitor : IDisposable
{
    /// <summary>Server process supplying working-set, private-memory, and handle observations.</summary>
    private readonly Process _process;
    /// <summary>Workspace directory where ASP.NET Core may spool request data.</summary>
    private readonly string _aspNetTemp;
    /// <summary>Storage directory holding application-managed temporary files.</summary>
    private readonly string _applicationTemp;
    /// <summary>Backing data directory searched for temporary publication files.</summary>
    private readonly string _dataPath;
    /// <summary>Lock shared by peak updates and snapshot reads.</summary>
    private readonly object _sync = new();
    /// <summary>Timer that requests a sample every twenty milliseconds.</summary>
    private readonly Timer _timer;
    /// <summary>Peak observed byte counts for the process working set, private memory, ASP.NET spool files, application staging files, data-directory temporary files, and their combined temporary footprint, respectively.</summary>
    private long _peakWorkingSet, _peakPrivate, _peakAspNetTemp, _peakApplicationTemp, _peakDataPathTemp, _peakTotalTrackedTemp;
    /// <summary>Largest handle count observed on the server process.</summary>
    private int _peakHandles;
    /// <summary>Interlocked flag that excludes overlapping timer and snapshot samples.</summary>
    private int _sampling;

    /// <summary>Initializes a monitor and starts sampling the selected server.</summary>
    /// <param name="process">Server process to observe.</param>
    /// <param name="workspace">Fixture root containing the ASP.NET Core spool directory.</param>
    /// <param name="storage">Fixture storage root containing staging and data directories.</param>
    public ServerResourceMonitor(Process process, string workspace, string storage)
    {
        _process = process;
        _aspNetTemp = Path.Combine(workspace, "aspnet-temp");
        _applicationTemp = Path.Combine(storage, "temp");
        _dataPath = Path.Combine(storage, "data");
        _timer = new Timer(_ => Sample(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
    }

    /// <summary>Samples the current process and filesystem footprint, skipping concurrent samples and transient observation failures.</summary>
    private void Sample()
    {
        if (Interlocked.Exchange(ref _sampling, 1) != 0) return;
        try
        {
            _process.Refresh();
            var workingSet = _process.WorkingSet64;
            var privateBytes = _process.PrivateMemorySize64;
            var handles = _process.HandleCount;
            var aspNet = Size(_aspNetTemp);
            var application = Size(_applicationTemp);
            var dataTemporary = Directory.Exists(_dataPath) ? Directory.EnumerateFiles(_dataPath, ".tmp_*", SearchOption.TopDirectoryOnly).Sum(file => new FileInfo(file).Length) : 0;
            lock (_sync)
            {
                _peakWorkingSet = Math.Max(_peakWorkingSet, workingSet);
                _peakPrivate = Math.Max(_peakPrivate, privateBytes);
                _peakHandles = Math.Max(_peakHandles, handles);
                _peakAspNetTemp = Math.Max(_peakAspNetTemp, aspNet);
                _peakApplicationTemp = Math.Max(_peakApplicationTemp, application);
                _peakDataPathTemp = Math.Max(_peakDataPathTemp, dataTemporary);
                _peakTotalTrackedTemp = Math.Max(_peakTotalTrackedTemp, aspNet + application + dataTemporary);
            }
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { Volatile.Write(ref _sampling, 0); }
    }

    /// <summary>Requests a fresh sample and captures the resource high-water marks under the update lock.</summary>
    /// <returns>A report with sampled process and temporary storage peaks in bytes, plus the handle count.</returns>
    public object Snapshot()
    {
        Sample();
        lock (_sync) return new
        {
            peakWorkingSetBytes = _peakWorkingSet,
            peakPrivateBytes = _peakPrivate,
            peakHandleCount = _peakHandles,
            peakAspNetTempBytes = _peakAspNetTemp,
            peakApplicationTempBytes = _peakApplicationTemp,
            peakDataPathTempBytes = _peakDataPathTemp,
            peakTotalTrackedTempBytes = _peakTotalTrackedTemp,
            samplingIntervalMilliseconds = 20,
            managedAllocations = (long?)null,
            physicalDiskReadBytes = (long?)null,
            physicalDiskWriteBytes = (long?)null
        };
    }

    /// <summary>Totals the lengths of files below a temporary storage directory.</summary>
    /// <param name="path">Directory to sample recursively.</param>
    /// <returns>The total observed file length in bytes, or zero if the directory is absent.</returns>
    private static long Size(string path) => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length)
        : 0;

    /// <summary>Stops the timer that schedules resource sampling.</summary>
    public void Dispose() => _timer.Dispose();
}

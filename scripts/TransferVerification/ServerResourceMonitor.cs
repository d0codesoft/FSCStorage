using System.Diagnostics;

internal sealed class ServerResourceMonitor : IDisposable
{
    private readonly Process _process;
    private readonly string _aspNetTemp;
    private readonly string _applicationTemp;
    private readonly string _dataPath;
    private readonly object _sync = new();
    private readonly Timer _timer;
    private long _peakWorkingSet, _peakPrivate, _peakAspNetTemp, _peakApplicationTemp, _peakDataPathTemp, _peakTotalTrackedTemp;
    private int _peakHandles;
    private int _sampling;

    public ServerResourceMonitor(Process process, string workspace, string storage)
    {
        _process = process;
        _aspNetTemp = Path.Combine(workspace, "aspnet-temp");
        _applicationTemp = Path.Combine(storage, "temp");
        _dataPath = Path.Combine(storage, "data");
        _timer = new Timer(_ => Sample(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
    }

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

    private static long Size(string path) => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length)
        : 0;

    public void Dispose() => _timer.Dispose();
}

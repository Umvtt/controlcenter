namespace Hilt.App;

/// <summary>
/// Keeps one copy of Hilt running. Starting it again brings the first one to the front, and the installer uses
/// "--quit" to close it before replacing the file.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _show, _quit;
    private readonly ManualResetEvent _disposed = new(false);

    public bool IsFirst { get; }

    /// <param name="prefix">Where the names live. On Windows that is a place only administrators can enter.</param>
    public SingleInstance(string prefix)
    {
        _mutex = new Mutex(false, prefix + "Running");
        try { IsFirst = _mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsFirst = true; }

        if (!OperatingSystem.IsWindows()) return; // Named events only exist on Windows.
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + "Show");
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + "Quit");
        if (IsFirst) _quit.Reset();
    }

    public void AskToShow() => _show?.Set();

    /// <summary>False when the running copy is still there after a while.</summary>
    public bool AskToQuit()
    {
        if (IsFirst) return true;
        _quit?.Set();
        try
        {
            if (!_mutex.WaitOne(TimeSpan.FromSeconds(10))) return false;
        }
        catch (AbandonedMutexException) { }
        _mutex.ReleaseMutex();
        return true;
    }

    public void Listen(Action show, Action quit)
    {
        if (_show is null || _quit is null) return;
        new Thread(() =>
        {
            while (true)
            {
                switch (WaitHandle.WaitAny([_disposed, _show, _quit]))
                {
                    case 1: show(); break;
                    case 2: quit(); return;
                    default: return;
                }
            }
        }) { IsBackground = true, Name = "Single instance" }.Start();
    }

    public void Dispose()
    {
        _disposed.Set();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}

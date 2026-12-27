using Avalonia.Threading;
using Hilt.Core.Control;
using Hilt.Core.Host;

namespace Hilt.App.ViewModels;

public enum Page { Overview, Keyboard, Automation, SystemCheck, Settings }

public sealed class MainViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly ISystem _system;
    private readonly Log _log;
    private readonly CancellationTokenSource _stop = new();
    private Page _page;
    private string? _problem;
    private bool _isVisible;
    private BatteryReading? _battery;
    private DisplayState? _display;
    private bool _displayIsOld = true;
    private bool _reading;
    private int _round;

    public MainViewModel(AppServices services, Action<AppTheme> applyTheme)
    {
        _laptop = services.Laptop;
        _system = services.System;
        _log = services.Log;
        IsDemo = services.Demo;

        Overview = new(_laptop, RunAsync);
        Keyboard = new(_laptop, RunAsync);
        Automation = new(_laptop, RunAsync);
        SystemCheck = new(_laptop, RunAsync);
        Settings = new(_laptop, _system, _log, ShowProblem, applyTheme);
        Pages = new(page => Page = page,
            (Page.Overview, "Overview", "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z"),
            (Page.Keyboard, "Keyboard", "M20 5H4c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm-9 3h2v2h-2V8zm0 3h2v2h-2v-2zM8 8h2v2H8V8zm0 3h2v2H8v-2zm-1 2H5v-2h2v2zm0-3H5V8h2v2zm9 7H8v-2h8v2zm0-4h-2v-2h2v2zm0-3h-2V8h2v2zm3 3h-2v-2h2v2zm0-3h-2V8h2v2z"),
            (Page.Automation, "Automation", "M16.01 7L16 3h-2v4h-4V3H8v4h-.01C7 6.99 6 7.99 6 8.99v5.49L9.5 18v3h5v-3l3.5-3.51v-5.5c0-1-1-2-1.99-1.99z"),
            (Page.SystemCheck, "System check", "M12 1L3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4zm-2 16l-4-4 1.41-1.41L10 14.17l6.59-6.59L18 9l-8 8z"),
            (Page.Settings, "Settings", "M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z"));
        Pages.Show(p => p == _page);
        DismissProblem = new Command(() => Problem = null);
        OpenSystemCheck = new Command(() => Page = Page.SystemCheck);

        _laptop.Changed += () =>
        {
            _displayIsOld = true; // The refresh rate may be what changed.
            Dispatcher.UIThread.Post(ShowState);
        };
        _laptop.Problem += message => Dispatcher.UIThread.Post(() => ShowProblem(message));
    }

    public OverviewViewModel Overview { get; }
    public KeyboardViewModel Keyboard { get; }
    public AutomationViewModel Automation { get; }
    public SystemCheckViewModel SystemCheck { get; }
    public SettingsViewModel Settings { get; }
    public ChoiceGroup<Page> Pages { get; }
    public Command DismissProblem { get; }
    public Command OpenSystemCheck { get; }
    public bool IsDemo { get; }

    public Page Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            Pages.Show(p => p == value);
            Raise(nameof(Content));
            Raise(nameof(ShowLockNotice));
        }
    }

    public object Content => _page switch
    {
        Page.Keyboard => Keyboard,
        Page.Automation => Automation,
        Page.SystemCheck => SystemCheck,
        Page.Settings => Settings,
        _ => Overview,
    };

    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    public bool IsConnected => _laptop.Support.Monitoring;
    public string ConnectionText => _laptop.Support.Checks.Count == 0 ? "Checking your laptop…"
        : IsDemo ? "Demo, no real hardware"
        : IsConnected ? "Connected to your laptop" : "Not connected";

    public bool ShowLockNotice => _page is Page.Overview or Page.Keyboard && _laptop.Support.Checks.Count > 0 && (!_laptop.CanSetPower || !_laptop.CanSetLighting);
    public string LockNotice => _laptop.NeedsUnlock ? "Some controls are locked until you confirm this laptop."
        : !_laptop.Support.Monitoring ? "Hilt could not connect to this laptop's firmware."
        : "Power modes are not available on this laptop.";

    /// <summary>Whether anybody can see the numbers. While hidden, Hilt asks the hardware for nothing.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            _round = 0;
            if (value) _ = ShowWindowDataAsync();
            else
            {
                Overview.History.Clear();
                _ = Task.Run(_system.ReleaseGpu);
            }
        }
    }

    public async Task StartAsync()
    {
        await RunAsync(_laptop.StartAsync);
        ShowState();
        await LoopAsync();
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            await RunAsync(() => _laptop.TickAsync(PowerWatcher.Now));
            if (_isVisible) await RunAsync(ReadAsync);
            try { await Task.Delay(PowerWatcher.Interval, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ShowWindowDataAsync()
    {
        await RunAsync(ReadAsync);
        await Settings.LoadAsync();
    }

    /// <summary>One reading at a time. The window may be opened in the middle of one, which then fills it.</summary>
    private async Task ReadAsync()
    {
        if (_reading) return;
        _reading = true;
        try { await ReadOnceAsync(); }
        finally { _reading = false; }
    }

    private async Task ReadOnceAsync()
    {
        var round = _round++;
        var readDisplay = round % 3 == 0 || _displayIsOld;
        _displayIsOld = false;
        var status = await _laptop.ReadStatusAsync();
        var (system, gpu, display) = await Task.Run(() =>
        {
            var reading = _system.Read();
            // Battery capacity and screen modes change rarely and take longer to read.
            if (round % 5 == 0) _battery = _system.ReadBattery();
            // Asking the NVIDIA chip anything keeps it awake, which costs a lot of battery.
            GpuReading? graphics = null;
            if (reading.OnBattery) _system.ReleaseGpu();
            else graphics = _system.ReadGpu();
            if (readDisplay) _display = _system.GetDisplay();
            return (reading, graphics, _display);
        });
        if (!_isVisible)
        {
            // The window was closed while this was reading, possibly after the graphics chip had been let go.
            await Task.Run(_system.ReleaseGpu);
            return;
        }
        Overview.ShowReadings(status, system, gpu, _battery);
        Overview.ShowDisplay(display);
        Automation.ShowDisplay(display);
    }

    private void ShowState()
    {
        Overview.ShowState();
        Keyboard.ShowState();
        SystemCheck.ShowState();
        Raise(nameof(IsConnected));
        Raise(nameof(ConnectionText));
        Raise(nameof(ShowLockNotice));
        Raise(nameof(LockNotice));
        StateChanged?.Invoke();
    }

    /// <summary>For the tray menu.</summary>
    public event Action? StateChanged;

    public void ShowProblem(string message) => Problem = message;

    /// <summary>Runs work so that an unexpected error becomes a message instead of a crash.</summary>
    private async Task RunAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _log.Write($"Unexpected: {e}");
            ShowProblem($"Something went wrong: {e.Message}");
        }
    }

    public void Stop() => _stop.Cancel();
}

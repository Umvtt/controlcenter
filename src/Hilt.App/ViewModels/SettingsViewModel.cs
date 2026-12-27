using Hilt.Core.Control;
using Hilt.Core.Host;

namespace Hilt.App.ViewModels;

public sealed class SettingsViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly ISystem _system;
    private readonly Action<string> _problem;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private bool? _startWithWindows;
    private bool? _wantedStart;

    public SettingsViewModel(LaptopController laptop, ISystem system, Log log, Action<string> problem, Action<AppTheme> applyTheme)
    {
        _laptop = laptop;
        _system = system;
        _problem = problem;
        Themes = new(theme => { laptop.Save(s => s with { Theme = theme }); applyTheme(theme); },
            (AppTheme.System, "Same as Windows", ""), (AppTheme.Light, "Light", ""), (AppTheme.Dark, "Dark", ""));
        Themes.Show(t => t == laptop.Settings.Theme);
        OpenLog = new Command(() =>
        {
            try { system.OpenFolder(log.Folder); }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { problem($"The folder could not be opened: {e.Message}"); }
        });
    }

    public ChoiceGroup<AppTheme> Themes { get; }
    public Command OpenLog { get; }
    public string Version => $"Hilt {Report.Version}";

    public bool CanStartWithWindows => _startWithWindows is not null;
    public string StartDetail { get; private set; } = "Opens quietly in the tray after you sign in.";

    public bool StartWithWindows
    {
        get => _startWithWindows == true;
        set
        {
            if (value == _startWithWindows) return;
            // Shown at once, so that a second click right after the first one counts too.
            _startWithWindows = _wantedStart = value;
            _ = SetStartAsync();
        }
    }

    public bool KeepInTray
    {
        get => _laptop.Settings.KeepInTray;
        set { _laptop.Save(s => s with { KeepInTray = value }); Raise(); }
    }

    public bool ReapplyOnStart
    {
        get => _laptop.Settings.ReapplyOnStart;
        set { _laptop.Save(s => s with { ReapplyOnStart = value }); Raise(); }
    }

    public bool MatchWindowsPowerMode
    {
        get => _laptop.Settings.MatchWindowsPowerMode;
        set { _laptop.Save(s => s with { MatchWindowsPowerMode = value }); Raise(); }
    }

    public async Task LoadAsync()
    {
        await _startGate.WaitAsync();
        try { await ReadStartAsync(); }
        finally { _startGate.Release(); }
    }

    private async Task ReadStartAsync()
    {
        try
        {
            var (enabled, reason) = await Task.Run(() => (_system.GetStartWithWindows(out var why), why));
            if (_wantedStart is not null) return; // Clicked again meanwhile.
            _startWithWindows = enabled;
            StartDetail = reason ?? "Opens quietly in the tray after you sign in.";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _startWithWindows = null;
            StartDetail = $"Task Scheduler could not be read: {e.Message}";
        }
        RaiseAll();
    }

    private async Task SetStartAsync()
    {
        await _startGate.WaitAsync();
        try
        {
            if (_wantedStart is not { } enabled) return; // The change before this one already did it.
            _wantedStart = null;
            try { await Task.Run(() => _system.SetStartWithWindows(enabled)); }
            catch (Exception e) when (e is not OutOfMemoryException) { _problem(e.Message); }
            await ReadStartAsync();
        }
        finally { _startGate.Release(); }
    }
}

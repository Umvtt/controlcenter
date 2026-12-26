using System.Diagnostics;
using Hilt.Core.Control;
using Hilt.Core.Host;

namespace Hilt.App.ViewModels;

public sealed class SettingsViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly ISystem _system;
    private readonly Action<string> _problem;
    private bool? _startWithWindows;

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
            try { Process.Start(new ProcessStartInfo(log.Folder) { UseShellExecute = true })?.Dispose(); }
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
        set { if (value != _startWithWindows) _ = SetStartAsync(value); }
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
        try
        {
            var (enabled, reason) = await Task.Run(() => (_system.GetStartWithWindows(out var why), why));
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

    private async Task SetStartAsync(bool enabled)
    {
        try { await Task.Run(() => _system.SetStartWithWindows(enabled)); }
        catch (Exception e) when (e is not OutOfMemoryException) { _problem(e.Message); }
        await LoadAsync();
    }
}

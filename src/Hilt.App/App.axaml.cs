using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Hilt.App.ViewModels;
using Hilt.App.Views;
using Hilt.Core.Control;

namespace Hilt.App;

public sealed class App : Application
{
    public static AppServices Services { get; set; } = null!;

    private MainViewModel _main = null!;
    private MainWindow _window = null!;
    private IClassicDesktopStyleApplicationLifetime _desktop = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        _desktop = desktop;

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Services.Log.Write($"Interface error: {e.Exception}");
            _main?.ShowProblem($"Something went wrong: {e.Exception.Message}");
            e.Handled = true;
        };

        ApplyTheme(Services.Laptop.Settings.Theme);
        _main = new MainViewModel(Services, ApplyTheme);
        _window = new MainWindow { DataContext = _main };
        _window.Closing += (_, e) =>
        {
            if (e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (Services.Laptop.Settings.KeepInTray) _window.Hide();
            else Quit();
        };

        CreateTray();
        Services.Instance?.Listen(() => Dispatcher.UIThread.Post(ShowWindow), () => Dispatcher.UIThread.Post(Quit));
        if (!Services.StartHidden) ShowWindow();
        _ = _main.StartAsync();
    }

    private void ApplyTheme(AppTheme theme) => RequestedThemeVariant = theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    private void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void Quit()
    {
        _main.Stop();
        _desktop.Shutdown();
    }

    private void CreateTray()
    {
        var menu = new NativeMenu();
        var modes = ModeText.All.Select(mode =>
        {
            var item = new NativeMenuItem(ModeText.Name(mode)) { ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) => _ = Services.Laptop.SetModeAsync(mode);
            menu.Add(item);
            return (Mode: mode, Item: item);
        }).ToArray();
        menu.Add(new NativeMenuItemSeparator());
        var open = new NativeMenuItem("Open Hilt");
        open.Click += (_, _) => ShowWindow();
        menu.Add(open);
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit();
        menu.Add(quit);

        var tray = new TrayIcon { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Hilt/Assets/hilt.ico"))), Menu = menu };
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, [tray]);

        void Update()
        {
            foreach (var (mode, item) in modes)
            {
                item.IsChecked = Services.Laptop.AppliedMode == mode;
                item.IsEnabled = Services.Laptop.CanSetPower;
            }
            tray.ToolTipText = Services.Laptop.AppliedMode is { } applied ? $"Hilt: {ModeText.Name(applied)}" : "Hilt";
        }
        _main.StateChanged += Update;
        Update();
    }
}

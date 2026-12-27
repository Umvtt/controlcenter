using Page = Hilt.App.ViewModels.Page;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Hilt.App;
using Hilt.App.ViewModels;
using Hilt.App.Views;
using Hilt.Core.Control;
using Hilt.Core.Firmware;
using Hilt.Core.Host;

namespace Hilt.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Drives the real window with a simulated laptop. Set HILT_SHOTS to a folder to keep the pictures.</summary>
public sealed class InterfaceTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
    private readonly string _folder = Directory.CreateTempSubdirectory("hilt").FullName;
    private readonly SimulatedSystem _system = new();

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private Task Run(Func<MainWindow, MainViewModel, LaptopController, Task> test, SimulatedSystem? system = null, Func<AppSettings, AppSettings>? settings = null, Size? size = null) =>
        Session.Dispatch(async () =>
        {
            var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
            if (settings is not null) store.Update(settings);
            using var laptop = new LaptopController(system ?? _system, store, _ => { }, FirmwareChannelTests.Fast, TimeSpan.Zero);
            var main = new MainViewModel(new AppServices(laptop, system ?? _system, new Log(Path.Combine(_folder, "log.txt")), null, false, false),
                t => Application.Current!.RequestedThemeVariant = t == AppTheme.Light ? ThemeVariant.Light : ThemeVariant.Dark);
            var window = new MainWindow { DataContext = main };
            if (size is { } s) (window.Width, window.Height) = (s.Width, s.Height);
            if (Environment.GetEnvironmentVariable("HILT_SCALE") is { Length: > 0 } scale) window.SetRenderScaling(double.Parse(scale));
            window.Show();
            _ = main.StartAsync();
            await Settle();
            await test(window, main, laptop);
            main.Stop();
            window.Close();
            return true;
        }, CancellationToken.None);

    private static async Task Settle(int milliseconds = 250)
    {
        await Task.Delay(milliseconds);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static void Shot(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("HILT_SHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        frame.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static T Find<T>(Window window, string label) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.IsEffectivelyVisible &&
            (Avalonia.Automation.AutomationProperties.GetName(c) == label || (c as ContentControl)?.Content as string == label));

    private static async Task Click(Window window, Control control)
    {
        control.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await Settle();
    }

    private static void FillHistory(MainViewModel main)
    {
        // Both lines end at the numbers shown beside them.
        static int Shown(string text) => int.Parse(text.TrimEnd('°'));
        static double Cpu(int i) => 12 * Math.Sin(i / 9.0) + 3 * Math.Sin(i * 1.7);
        static double Gpu(int i) => 8 * Math.Sin(i / 14.0 + 1);
        double cpu = Shown(main.Overview.CpuTemperature) - Cpu(89), gpu = Shown(main.Overview.GpuTemperature) - Gpu(89);
        main.Overview.History.Clear();
        for (var i = 0; i < 90; i++)
            main.Overview.History.Add((int)Math.Round(cpu + Cpu(i)), (int)Math.Round(gpu + Gpu(i)));
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task Every_page_draws(AppTheme theme) => Run(async (window, main, _) =>
    {
        Application.Current!.RequestedThemeVariant = theme == AppTheme.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        foreach (var page in Enum.GetValues<Page>())
        {
            main.Page = page;
            await Settle(100);
            if (page == Page.Overview) FillHistory(main);
            await Settle(50);
            Shot(window, $"{page}-{theme}");
        }
    }, settings: s => s with
    {
        Mode = PowerMode.Gaming, Automation = true, OnBattery = new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true },
        Lighting = new() { OneColor = false, Left = new(255, 60, 20), Middle = new(180, 0, 255), Right = new(0, 150, 255) },
    });

    [Theory]
    [InlineData(1920, 1032, 1080, 820)] // 1080p at 100% keeps the preferred size.
    [InlineData(1536, 816, 1080, 768)] // 125%
    [InlineData(1280, 672, 1080, 624)] // 150%
    [InlineData(1097, 569, 1073, 521)] // 175%
    [InlineData(1024, 720, 1000, 672)]
    public Task The_window_fits_beside_the_taskbar(double usableWidth, double usableHeight, double width, double height) => Run(async (window, _, _) =>
    {
        window.FitTo(new Size(usableWidth, usableHeight));
        await Settle(50);
        Assert.Equal(new Size(width, height), window.ClientSize);
        Assert.True(Find<RadioButton>(window, "Settings").IsEffectivelyVisible);
    });

    [Fact]
    public Task Hidden_window_lets_the_graphics_chip_sleep_even_when_closed_during_a_reading() => Run(async (window, main, _) =>
    {
        using var reading = new ManualResetEventSlim();
        using var closed = new ManualResetEventSlim();
        _system.BeforeGpu = () => { reading.Set(); closed.Wait(3000); };
        for (var i = 0; i < 40 && !reading.IsSet; i++) await Settle(100);
        Assert.True(reading.IsSet);
        window.Hide();
        await Settle(100);
        closed.Set();
        await Settle(400);
        Assert.False(main.IsVisible);
        Assert.False(_system.GpuInUse);
    });

    [Fact]
    public Task Hidden_window_stops_the_keyboard_animation() => Run(async (window, main, _) =>
    {
        main.Page = Page.Keyboard;
        await Settle();
        var preview = window.GetVisualDescendants().OfType<Hilt.App.Controls.KeyboardPreview>().Single();
        Assert.True(preview.IsTicking);
        window.Hide();
        await Settle();
        Assert.False(preview.IsTicking);
        window.Show();
        await Settle();
        Assert.True(preview.IsTicking);
    }, settings: s => s with { Lighting = new() { Effect = LightEffect.Rainbow } });

    [Fact]
    public Task Refresh_rate_does_not_jump_back_after_a_change() => Run(async (window, main, _) =>
    {
        await Click(window, Find<RadioButton>(window, "60 Hz"));
        for (var i = 0; i < 30; i++)
        {
            await Settle(100);
            Assert.True(main.Overview.RefreshRates.Items.Single(r => r.Value == 60).IsSelected);
        }
    });

    [Fact]
    public Task Clicking_a_mode_sends_it() => Run(async (window, main, laptop) =>
    {
        Assert.True(main.Overview.ShowModeHint);
        Shot(window, "Overview-first-start");
        await Click(window, Find<RadioButton>(window, "Office"));
        Assert.Equal(PowerMode.Office, laptop.AppliedMode);
        Assert.Equal(2, _system.Firmware.Mode);
        Assert.False(main.Overview.ShowModeHint);
    });

    [Fact]
    public Task A_mode_that_fails_is_not_shown_as_selected() => Run(async (window, main, _) =>
    {
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("access denied");
        await Click(window, Find<RadioButton>(window, "Office"));
        await Settle();
        Assert.False(Find<RadioButton>(window, "Office").IsChecked);
        Assert.Contains("access denied", main.Problem);
        Shot(window, "Overview-problem");
    });

    [Fact]
    public Task Refresh_rate_buttons_work() => Run(async (window, _, _) =>
    {
        await Click(window, Find<RadioButton>(window, "60 Hz"));
        Assert.Equal(60, _system.GetDisplay().RefreshRate);
    });

    [Fact]
    public Task Dragging_the_color_ends_with_the_newest_color() => Run(async (window, main, laptop) =>
    {
        main.Page = Page.Keyboard;
        await Settle();
        for (var hue = 0; hue <= 240; hue += 2) main.Keyboard.Hue = hue;
        await Settle(600);
        Assert.Equal(KeyboardViewModel.FromHsv(240, main.Keyboard.Saturation), laptop.Settings.Lighting!.Left);
        var sent = _system.Firmware.Sent.Where(s => s.StartsWith("00FB0001")).ToList();
        Assert.InRange(sent.Count, 1, 6);
        var last = laptop.Settings.Lighting.Left;
        Assert.Equal($"00FB000106000000{last.B:X2}{last.G:X2}{last.R:X2}12", sent[^1]);
    });

    [Fact]
    public Task Zones_are_picked_on_the_drawing() => Run(async (window, main, laptop) =>
    {
        main.Page = Page.Keyboard;
        await Settle();
        Assert.True(main.Keyboard.ShowHint);
        Shot(window, "Keyboard-first-start");
        await Click(window, Find<RadioButton>(window, "Three zones"));
        Assert.False(main.Keyboard.ShowHint);
        var drawing = window.GetVisualDescendants().OfType<App.Controls.KeyboardPreview>().Single();
        drawing.BringIntoView();
        await Settle(50);
        var right = drawing.TranslatePoint(new Point(drawing.Bounds.Width * 0.9, 40), window)!.Value;
        window.MouseDown(right, MouseButton.Left);
        window.MouseUp(right, MouseButton.Left);
        Assert.Equal(KeyboardZone.Right, main.Keyboard.Zone);
        main.Keyboard.Hex = "#00FF28";
        await Settle();
        Assert.Equal(new Rgb(0, 255, 0x28), laptop.Settings.Lighting!.Right);
        Assert.NotEqual(new Rgb(0, 255, 0x28), laptop.Settings.Lighting.Left);
        main.Keyboard.Hex = "#00F";
        Assert.True(main.Keyboard.HexIsWrong);
        Assert.Equal(new Rgb(0, 255, 0x28), laptop.Settings.Lighting.Right);
    });

    [Fact]
    public Task An_unknown_Excalibur_shows_what_is_locked_and_can_be_unlocked() => Run(async (window, main, laptop) =>
    {
        Assert.True(main.ShowLockNotice);
        Shot(window, "Overview-locked");
        await Click(window, Find<Button>(window, "Open System check"));
        Shot(window, "SystemCheck-locked");
        await Click(window, Find<Button>(window, "Unlock controls"));
        Assert.True(laptop.CanSetPower);
        main.Page = Page.Overview;
        Assert.False(main.ShowLockNotice);
    }, new SimulatedSystem { Identity = new SimulatedSystem().Identity with { Model = "EXCALIBUR G870" }, VendorAppRunning = true });

    [Fact]
    public Task Switching_start_with_Windows_on_and_quickly_off_ends_off() => Run(async (_, main, _) =>
    {
        await main.Settings.LoadAsync();
        _system.BeforeStartWithWindows = () => Thread.Sleep(100);
        main.Settings.StartWithWindows = true;
        main.Settings.StartWithWindows = false;
        await Settle(600);
        Assert.False(main.Settings.StartWithWindows);
        Assert.False(_system.GetStartWithWindows(out _));
        main.Settings.StartWithWindows = true;
        main.Settings.StartWithWindows = false;
        main.Settings.StartWithWindows = true;
        await Settle(600);
        Assert.True(main.Settings.StartWithWindows);
        Assert.True(_system.GetStartWithWindows(out _));
    });

    [Fact]
    public Task Hidden_means_no_firmware_traffic() => Run(async (window, main, _) =>
    {
        window.Hide();
        await Settle(300);
        var before = _system.Firmware.Sent.Count;
        await Settle(4500);
        Assert.Equal(before, _system.Firmware.Sent.Count);
    });

    [Fact]
    public Task Fits_the_smallest_window() => Run(async (window, main, _) =>
    {
        foreach (var page in Enum.GetValues<Page>())
        {
            main.Page = page;
            await Settle(80);
            Shot(window, $"Small-{page}");
        }
    }, size: new Size(940, 600));

    [Fact]
    public Task A_typed_color_is_kept_exactly() => Run(async (_, main, laptop) =>
    {
        main.Page = Page.Keyboard;
        await Settle();
        main.Keyboard.Hex = "#FF0001";
        await Settle(400);
        Assert.Equal(new Rgb(255, 0, 1), laptop.Settings.Lighting!.Left);
    }, settings: s => s with { Lighting = new() });

    [Fact]
    public Task Saved_lights_that_were_not_sent_can_be_picked() => Run(async (window, main, laptop) =>
    {
        main.Page = Page.Keyboard;
        await Settle();
        await Click(window, Find<RadioButton>(window, "High"));
        await Settle();
        Assert.Contains(_system.Firmware.Sent, s => s.StartsWith("00FB0001"));
        Assert.Equal(new Rgb(1, 2, 3), laptop.Settings.Lighting!.Left);
    }, settings: s => s with { ReapplyOnStart = false, Lighting = new() { Left = new(1, 2, 3) } });

    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(0, 150, 255)]
    [InlineData(255, 179, 61)]
    [InlineData(255, 255, 255)]
    public void Slider_positions_match_the_color(byte r, byte g, byte b)
    {
        var (hue, saturation) = KeyboardViewModel.ToHueAndSaturation(new(r, g, b));
        var back = KeyboardViewModel.FromHsv(hue, saturation);
        Assert.InRange(Math.Abs(back.R - r) + Math.Abs(back.G - g) + Math.Abs(back.B - b), 0, 3);
    }
}

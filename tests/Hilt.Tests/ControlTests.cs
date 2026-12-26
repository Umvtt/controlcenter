using Hilt.Core.Control;
using Hilt.Core.Firmware;
using Hilt.Core.Host;
using Hilt.Core.Machine;

namespace Hilt.Tests;

public class SupportTests
{
    private static readonly MachineIdentity G911 = new SimulatedSystem().Identity;
    private static readonly StatusReading Status = new(60, 55, 2000, 2000, LightLevel.High);

    private static Support Evaluate(MachineIdentity? machine = null, bool answers = true, int? version = 512) =>
        Support.Evaluate(machine ?? G911, answers ? Status : null, "no answer", version is { } v ? new(v, 1) : null, "no version", false);

    [Fact]
    public void A_confirmed_G911_gets_everything()
    {
        var support = Evaluate();
        Assert.True(support.Monitoring);
        Assert.Equal((Access.Allowed, Access.Allowed), (support.Power, support.Lighting));
        Assert.All(support.Checks, c => Assert.Equal(CheckOutcome.Pass, c.Outcome));
    }

    [Fact]
    public void Another_brand_gets_nothing_even_if_something_answers()
    {
        var support = Evaluate(new("ASUS", "ROG Strix", "X", "1", "Intel", G911.ProcessorId));
        Assert.Equal((false, Access.Blocked, Access.Blocked), (support.Monitoring, support.Power, support.Lighting));
    }

    [Fact] public void Another_Excalibur_needs_consent() => Assert.Equal(Access.NeedsConsent, Evaluate(G911 with { Model = "EXCALIBUR G870" }).Power);
    [Fact] public void Silent_firmware_blocks_everything() => Assert.Equal(Access.Blocked, Evaluate(answers: false).Lighting);
    [Fact] public void Old_firmware_needs_consent_for_power_only() => Assert.Equal((Access.NeedsConsent, Access.Allowed), (Evaluate(version: 261).Power, Evaluate(version: 261).Lighting));
    [Fact] public void Unknown_firmware_version_needs_consent() => Assert.Equal(Access.NeedsConsent, Evaluate(version: null).Power);

    [Theory]
    [InlineData("Intel64 Family 6 Model 141 Stepping 1", true)] // i7-11800H
    [InlineData("Intel64 Family 6 Model 154 Stepping 3", true)] // i7-12700H
    [InlineData("Intel64 Family 6 Model 183 Stepping 1", true)] // i7-13700HX, i9-14900HX
    [InlineData("Intel64 Family 6 Model 165 Stepping 2", false)] // i7-10750H
    [InlineData("Intel64 Family 6 Model 158 Stepping 10", false)] // i7-9750H
    [InlineData("AMD64 Family 25 Model 80 Stepping 0", false)]
    [InlineData("", false)]
    public void Processor_generation(string id, bool modern) => Assert.Equal(modern, Support.IsModernIntel(id));
}

public class PowerWatcherTests
{
    private readonly PowerWatcher _watcher = new();
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    private PowerEvent Tick(bool onBattery, double seconds = 2) => _watcher.Tick(onBattery, _now += TimeSpan.FromSeconds(seconds));

    [Fact]
    public void A_change_must_hold_for_two_ticks()
    {
        Assert.Equal(PowerEvent.None, Tick(false));
        Assert.Equal(PowerEvent.None, Tick(true));
        Assert.Equal(PowerEvent.Unplugged, Tick(true));
        Assert.Equal(PowerEvent.None, Tick(true));
        Assert.Equal(PowerEvent.None, Tick(false));
        Assert.Equal(PowerEvent.PluggedIn, Tick(false));
    }

    [Fact]
    public void A_loose_plug_is_ignored()
    {
        Tick(false);
        for (var i = 0; i < 20; i++) Assert.Equal(PowerEvent.None, Tick(i % 2 == 0));
    }

    [Fact]
    public void A_long_gap_means_sleep()
    {
        Tick(false);
        Assert.Equal(PowerEvent.Resumed, Tick(true, seconds: 3600));
        Assert.True(_watcher.OnBattery);
        Assert.Equal(PowerEvent.None, Tick(true));
    }
}

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hilt").FullName;
    private string File1 => Path.Combine(_folder, "sub", "settings.json");
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Survives_a_round_trip()
    {
        var saved = new SettingsStore(File1).Update(s => s with
        {
            Mode = PowerMode.Office,
            Lighting = new() { OneColor = false, Middle = new(1, 2, 3), Effect = LightEffect.Breathing },
            OnBattery = new() { RefreshRate = 60, LightsOff = true },
            Theme = AppTheme.Dark,
        });
        Assert.Equal(saved, new SettingsStore(File1).Current);
        Assert.False(File.Exists(File1 + ".new"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Mode\": ")]
    [InlineData("[]")]
    [InlineData("{ \"Mode\": \"Turbo\" }")]
    [InlineData("{ \"Lighting\": { \"Left\": \"red\" } }")]
    public void A_damaged_file_gives_defaults_and_is_kept(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, content);
        var store = new SettingsStore(File1);
        Assert.Equal(new AppSettings(), store.Current);
        Assert.NotNull(store.LoadProblem);
        Assert.Equal(content, File.ReadAllText(File1 + ".unreadable"));
    }

    [Fact]
    public void Out_of_range_values_are_dropped()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, """{ "Mode": 7, "PluggedIn": null, "OnBattery": { "RefreshRate": -5 }, "Lighting": { "Level": 9, "Effect": 12 } }""");
        var settings = new SettingsStore(File1).Current;
        Assert.Null(settings.Mode);
        Assert.Equal(new PowerRule(), settings.PluggedIn);
        Assert.Null(settings.OnBattery.RefreshRate);
        Assert.Equal((LightLevel.High, LightEffect.Static), (settings.Lighting!.Level, settings.Lighting.Effect));
    }
}

public sealed class ControllerTests : IDisposable
{
    private const string Office = "00FB00030200000000000000", Gaming = "00FB00030100000000000000", High = "00FB00030000000000000000", LightsOff = "00FB00010600000000000000";

    private readonly string _folder = Directory.CreateTempSubdirectory("hilt").FullName;
    private readonly SimulatedSystem _system = new();
    private readonly List<string> _problems = [];
    private readonly List<LaptopController> _open = [];
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public void Dispose()
    {
        foreach (var laptop in _open) laptop.Dispose();
        Directory.Delete(_folder, true);
    }

    private LaptopController Create(SimulatedSystem? system = null, Func<AppSettings, AppSettings>? settings = null)
    {
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        if (settings is not null) store.Update(settings);
        var laptop = new LaptopController(system ?? _system, store, _ => { }, FirmwareChannelTests.Fast, TimeSpan.Zero);
        laptop.Problem += _problems.Add;
        _open.Add(laptop);
        return laptop;
    }

    private List<string> Writes(SimulatedSystem? system = null) => [.. (system ?? _system).Firmware.Sent.Where(s => s.StartsWith("00FB"))];

    private async Task Tick(LaptopController laptop, int times = 1, double seconds = 2)
    {
        for (var i = 0; i < times; i++) await laptop.TickAsync(_now += TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public async Task First_start_changes_nothing()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await Tick(laptop, 5);
        await laptop.ReadStatusAsync();
        Assert.Empty(Writes());
        Assert.Null(laptop.AppliedMode);
    }

    [Fact]
    public async Task A_choice_is_applied_saved_and_restored()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        Assert.Equal([Office], Writes());
        Assert.Equal(PowerMode.Office, _system.WindowsPowerMode);

        var later = new SimulatedSystem();
        await Create(later).StartAsync();
        Assert.Equal([Office], Writes(later));
    }

    [Fact]
    public async Task A_foreign_computer_is_never_contacted()
    {
        var other = new SimulatedSystem { Identity = new("LENOVO", "Legion 5", "LNV", "1", "Intel", "Intel64 Family 6 Model 141 Stepping 1") };
        var laptop = Create(other, s => s with { Mode = PowerMode.Office, Lighting = new(), Unlocked = true });
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Gaming);
        await laptop.SetLightingAsync(new());
        await Tick(laptop, 20, 10);
        Assert.Empty(other.Firmware.Sent);
        Assert.Equal(2, _problems.Count);
    }

    [Fact]
    public async Task An_unconfirmed_model_waits_for_consent()
    {
        var other = new SimulatedSystem { Identity = _system.Identity with { Model = "EXCALIBUR G870" } };
        var laptop = Create(other);
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        Assert.Empty(Writes(other));
        laptop.Save(s => s with { Unlocked = true });
        await laptop.SetModeAsync(PowerMode.Office);
        Assert.Equal([Office], Writes(other));
    }

    [Fact]
    public async Task A_failed_change_is_reported_and_not_remembered()
    {
        var laptop = Create();
        await laptop.StartAsync();
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("access denied");
        await laptop.SetModeAsync(PowerMode.Office);
        Assert.Contains("access denied", Assert.Single(_problems));
        Assert.Null(laptop.AppliedMode);
        Assert.Null(laptop.Settings.Mode);
    }

    [Fact]
    public async Task The_charger_switches_everything_and_back()
    {
        var laptop = Create(settings: s => s with { Mode = PowerMode.Gaming, Lighting = new() });
        await laptop.StartAsync();
        await laptop.SetAutomationAsync(true, new() { Mode = PowerMode.HighPerformance, RefreshRate = 165 }, new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true });
        Assert.Equal(PowerMode.HighPerformance, laptop.AppliedMode);

        _system.OnBattery = true;
        await Tick(laptop, 2);
        Assert.Equal(PowerMode.Office, laptop.AppliedMode);
        Assert.Equal(60, _system.GetDisplay().RefreshRate);
        Assert.True(laptop.LightsPaused);
        Assert.Equal(LightsOff, Writes()[^1]);
        Assert.Equal(LightLevel.High, laptop.Settings.Lighting!.Level); // The choice itself is kept.

        _system.OnBattery = false;
        await Tick(laptop, 2);
        Assert.Equal(PowerMode.HighPerformance, laptop.AppliedMode);
        Assert.Equal(165, _system.GetDisplay().RefreshRate);
        Assert.False(laptop.LightsPaused);
        Assert.NotEqual(LightsOff, Writes()[^1]);
        Assert.Empty(_problems);
    }

    [Fact]
    public async Task A_manual_choice_wins_until_the_charger_changes_even_after_sleep()
    {
        var laptop = Create(settings: s => s with { Automation = true, PluggedIn = new() { Mode = PowerMode.HighPerformance }, OnBattery = new() { Mode = PowerMode.Office } });
        await laptop.StartAsync();
        Assert.Equal([High], Writes());
        await laptop.SetModeAsync(PowerMode.Gaming);
        await Tick(laptop, 3);
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal([High, Gaming, Gaming], Writes());

        _system.OnBattery = true;
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal(PowerMode.Office, laptop.AppliedMode);
    }

    [Fact]
    public async Task A_rate_the_screen_does_not_have_is_skipped()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetRefreshRateAsync(240);
        Assert.Equal(165, _system.GetDisplay().RefreshRate);
        Assert.Empty(_problems);
    }

    [Fact]
    public async Task Firmware_that_wakes_up_late_is_found_and_choices_restored()
    {
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("not ready");
        var laptop = Create(settings: s => s with { Mode = PowerMode.Office });
        await laptop.StartAsync();
        Assert.False(laptop.Support.Monitoring);
        _system.Firmware.BeforeSend = null;
        await Tick(laptop, 4);
        Assert.True(laptop.Support.Monitoring);
        Assert.Equal([Office], Writes());
    }

    [Fact]
    public async Task Brightness_keys_are_followed_once_the_firmware_proved_it_reports_them()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetLightingAsync(new() { Level = LightLevel.High });
        await laptop.ReadStatusAsync();
        _system.Firmware.AlterReply = r => { r[20] = 1; return r; };
        await laptop.ReadStatusAsync();
        await Tick(laptop);
        Assert.Equal(LightLevel.Low, laptop.Settings.Lighting!.Level);
        Assert.Single(Writes()); // Only noted, nothing written back.
    }

    [Fact]
    public async Task Lights_that_were_reset_during_sleep_are_not_mistaken_for_a_choice()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await Tick(laptop);
        await laptop.SetLightingAsync(new() { Level = LightLevel.High });
        await laptop.ReadStatusAsync();
        // The window is opened right after waking up, before the app has noticed that the laptop slept.
        _system.Firmware.AlterReply = r => { r[20] = 0; return r; };
        await laptop.ReadStatusAsync();
        await Tick(laptop, 1, 3600);
        await Tick(laptop);
        Assert.Equal(LightLevel.High, laptop.Settings.Lighting!.Level);
        Assert.Equal(2, Writes().Count);
        Assert.Equal(Writes()[0], Writes()[1]);
    }

    [Fact]
    public async Task Firmware_that_always_says_zero_does_not_switch_the_lights_off_in_the_app()
    {
        _system.Firmware.AlterReply = r => { r[20] = 0; return r; };
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetLightingAsync(new() { Level = LightLevel.High });
        for (var i = 0; i < 5; i++) await laptop.ReadStatusAsync();
        Assert.Equal(LightLevel.High, laptop.Settings.Lighting!.Level);
    }

    [Fact]
    public async Task Only_the_four_known_commands_ever_reach_the_firmware()
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office, LightsOff = true } });
        await laptop.StartAsync();
        var random = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            switch (random.Next(5))
            {
                case 0: await laptop.SetModeAsync((PowerMode)random.Next(3)); break;
                case 1:
                    await laptop.SetLightingAsync(new()
                    {
                        Level = (LightLevel)random.Next(3), Effect = Enum.GetValues<LightEffect>()[random.Next(4)], OneColor = random.Next(2) == 0,
                        Left = new((byte)random.Next(256), 0, 9), Right = new(1, (byte)random.Next(256), 0),
                    });
                    break;
                case 2: _system.OnBattery = !_system.OnBattery; await Tick(laptop, 2); break;
                case 3: await laptop.ReadStatusAsync(); break;
                default: await Tick(laptop, 1, 60); break;
            }
        }
        string[] known = ["00FA0002", "00FA0102", "00FB0001", "00FB0003"];
        Assert.All(_system.Firmware.Sent, s => Assert.Contains(s[..8], known));
        Assert.Empty(_problems);
    }
}

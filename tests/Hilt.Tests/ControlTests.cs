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
    public void A_short_sleep_is_noticed_by_the_time_asleep()
    {
        var now = DateTimeOffset.UtcNow;
        var asleep = TimeSpan.FromHours(3);
        Assert.Equal(PowerEvent.None, _watcher.Tick(false, now, asleep));
        Assert.Equal(PowerEvent.None, _watcher.Tick(false, now += TimeSpan.FromSeconds(2), asleep + TimeSpan.FromMilliseconds(15)));
        Assert.Equal(PowerEvent.Resumed, _watcher.Tick(false, now += TimeSpan.FromSeconds(7), asleep += TimeSpan.FromSeconds(5)));
        Assert.Equal(PowerEvent.None, _watcher.Tick(false, now + TimeSpan.FromSeconds(2), asleep));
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

    [Fact]
    public void A_file_in_use_for_a_moment_is_read_a_moment_later()
    {
        new SettingsStore(File1).Update(s => s with { Theme = AppTheme.Dark });
        var held = new FileStream(File1, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var release = new Timer(_ => held.Dispose(), null, 250, Timeout.Infinite);
        var store = new SettingsStore(File1);
        Assert.Equal(AppTheme.Dark, store.Current.Theme);
        Assert.Null(store.LoadProblem);
    }

    [Fact]
    public void A_file_in_use_for_long_is_set_aside_before_it_is_replaced()
    {
        new SettingsStore(File1).Update(s => s with { Theme = AppTheme.Dark });
        var before = File.ReadAllText(File1);
        SettingsStore store;
        using (new FileStream(File1, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) store = new SettingsStore(File1);
        Assert.NotNull(store.LoadProblem);
        store.Update(s => s with { KeepInTray = false });
        Assert.Equal(before, File.ReadAllText(File1 + ".unreadable"));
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

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "Lighting": {}, "PluggedIn": {}, "SomethingFromTheFuture": [1, { "a": null }] }""")]
    public void Missing_values_get_their_defaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, content);
        var store = new SettingsStore(File1);
        Assert.Null(store.LoadProblem);
        Assert.Equal(new AppSettings() with { Lighting = store.Current.Lighting is null ? null : new() }, store.Current);
    }

    [Fact]
    public void No_damage_to_the_file_can_stop_the_app_from_starting()
    {
        new SettingsStore(File1).Update(s => s with { Mode = PowerMode.Gaming, Lighting = new(), OnBattery = new() { RefreshRate = 60 } });
        var good = File.ReadAllBytes(File1);
        var random = new Random(11);
        for (var i = 0; i < 3000; i++)
        {
            var bad = (byte[])good.Clone();
            for (var n = random.Next(1, 6); n > 0; n--) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            if (random.Next(4) == 0) bad = bad[..random.Next(bad.Length)];
            File.WriteAllBytes(File1, bad);
            var settings = new SettingsStore(File1).Current;
            // Whatever was read can be turned into commands and saved again.
            settings.Lighting?.ToCommands();
            if (settings.Mode is { } mode) FirmwareCommand.SetPowerMode(mode);
            Assert.Null(settings.OnBattery.RefreshRate is { } r && r is < 24 or > 1000 ? "out of range" : null);
        }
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
    private DateTimeOffset _now = PowerWatcher.Now;

    public void Dispose()
    {
        foreach (var laptop in _open) laptop.Dispose();
        Directory.Delete(_folder, true);
    }

    private LaptopController Create(SimulatedSystem? system = null, Func<AppSettings, AppSettings>? settings = null, TimeSpan wakeDelay = default)
    {
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        if (settings is not null) store.Update(settings);
        var laptop = new LaptopController(system ?? _system, store, _ => { }, FirmwareChannelTests.Fast, wakeDelay);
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
    public async Task Sleep_undoes_nothing_that_was_changed_by_hand()
    {
        _system.OnBattery = true;
        var laptop = Create(settings: s => s with { Automation = true, Lighting = new(), OnBattery = new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true } });
        await laptop.StartAsync();
        await laptop.SetRefreshRateAsync(165);
        await laptop.SetLightingAsync(new() { Left = new(1, 2, 3) });
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal(165, _system.GetDisplay().RefreshRate);
        Assert.False(laptop.LightsPaused);
        Assert.NotEqual(LightsOff, Writes()[^1]);
    }

    [Fact]
    public async Task Sleep_keeps_lights_off_that_the_rule_switched_off()
    {
        _system.OnBattery = true;
        var laptop = Create(settings: s => s with { Automation = true, Lighting = new(), OnBattery = new() { LightsOff = true } });
        await laptop.StartAsync();
        var before = Writes().Count;
        await Tick(laptop, 1, seconds: 3600);
        Assert.True(laptop.LightsPaused);
        Assert.Equal([LightsOff], Writes()[before..]); // Written again, because the laptop may have switched them on.
    }

    [Fact]
    public async Task Sleep_restores_nothing_when_nothing_was_set_since_the_start()
    {
        var laptop = Create(settings: s => s with { ReapplyOnStart = false, Mode = PowerMode.Office, Lighting = new() });
        await laptop.StartAsync();
        await Tick(laptop, 1, seconds: 3600);
        Assert.Empty(Writes());
    }

    [Fact]
    public async Task Changing_the_charger_during_sleep_applies_the_whole_rule()
    {
        var laptop = Create(settings: s => s with { Automation = true, Lighting = new(), OnBattery = new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true } });
        await laptop.StartAsync();
        _system.OnBattery = true;
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal((PowerMode.Office, 60, true), (laptop.AppliedMode, _system.GetDisplay().RefreshRate, laptop.LightsPaused));
        Assert.Equal(LightsOff, Writes()[^1]);
        _system.OnBattery = false;
        await Tick(laptop, 1, seconds: 3600);
        Assert.False(laptop.LightsPaused);
        Assert.NotEqual(LightsOff, Writes()[^1]);
    }

    [Fact]
    public async Task A_failed_check_does_not_undo_a_choice_when_it_recovers()
    {
        var laptop = Create(settings: s => s with { Automation = true, PluggedIn = new() { Mode = PowerMode.HighPerformance, RefreshRate = 60 } });
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        await laptop.SetRefreshRateAsync(165);
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("busy");
        await laptop.CheckAsync();
        Assert.False(laptop.Support.Monitoring);
        _system.Firmware.BeforeSend = null;
        await Tick(laptop, 20);
        Assert.True(laptop.Support.Monitoring);
        Assert.Equal([High, Office], Writes());
        Assert.Equal(165, _system.GetDisplay().RefreshRate);
    }

    [Fact]
    public async Task Editing_a_rule_changes_only_what_was_edited()
    {
        PowerRule plugged = new() { Mode = PowerMode.HighPerformance, RefreshRate = 165 }, battery = new() { Mode = PowerMode.Office };
        var laptop = Create(settings: s => s with { Automation = true, PluggedIn = plugged, OnBattery = battery });
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Gaming);
        await laptop.SetAutomationAsync(true, plugged, battery with { RefreshRate = 60 }); // The rule that is not in use.
        await laptop.SetAutomationAsync(true, plugged with { RefreshRate = 60 }, battery);
        Assert.Equal([High, Gaming], Writes());
        Assert.Equal(60, _system.GetDisplay().RefreshRate);
    }

    [Fact]
    public async Task Another_Casper_computer_is_never_contacted()
    {
        var other = new SimulatedSystem { Identity = _system.Identity with { Model = "NIRVANA X500", Board = "X500" } };
        var laptop = Create(other);
        await laptop.StartAsync();
        await Tick(laptop, 20, 10);
        Assert.Empty(other.Firmware.Sent);
    }

    [Fact]
    public async Task A_reading_from_before_a_new_brightness_is_not_a_key_press()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetLightingAsync(new() { Level = LightLevel.High });
        await laptop.ReadStatusAsync();
        // A slow power mode keeps the new lighting waiting, while a reading still sees the old one.
        using var hold = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        _system.BeforeWindowsPowerMode = () => { busy.Set(); hold.Wait(TimeSpan.FromSeconds(5)); };
        var mode = Task.Run(() => laptop.SetModeAsync(PowerMode.Gaming), TestContext.Current.CancellationToken);
        busy.Wait(TestContext.Current.CancellationToken);
        var lights = laptop.SetLightingAsync(new() { Level = LightLevel.Low });
        await laptop.ReadStatusAsync();
        await Tick(laptop);
        Assert.Equal(LightLevel.Low, laptop.Settings.Lighting!.Level);
        hold.Set();
        await Task.WhenAll(mode, lights);
        Assert.Equal(LightLevel.Low, laptop.Settings.Lighting!.Level);
    }

    [Fact]
    public async Task Settings_that_could_not_be_saved_are_saved_the_next_time()
    {
        var laptop = Create();
        await laptop.StartAsync();
        var blocked = Directory.CreateDirectory(Path.Combine(_folder, "settings.json.new"));
        laptop.Save(s => s with { Theme = AppTheme.Dark });
        Assert.Single(_problems);
        Assert.Equal(AppTheme.Dark, laptop.Settings.Theme);
        blocked.Delete();
        laptop.Save(s => s with { Theme = AppTheme.Dark });
        Assert.Equal(AppTheme.Dark, new SettingsStore(Path.Combine(_folder, "settings.json")).Current.Theme);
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
    public async Task A_version_that_comes_late_unlocks_and_restores_once()
    {
        _system.Firmware.BeforeSend = c => { if (c.Name.Contains("version")) throw new InvalidOperationException("busy"); };
        var laptop = Create(settings: s => s with { Mode = PowerMode.Office });
        await laptop.StartAsync();
        Assert.True(laptop.Support.Monitoring);
        Assert.False(laptop.CanSetPower);
        _system.Firmware.BeforeSend = null;
        await Tick(laptop, 20);
        Assert.True(laptop.CanSetPower);
        Assert.Equal([Office], Writes());
    }

    [Fact]
    public async Task A_version_that_never_comes_is_not_asked_for_forever_and_does_not_undo_choices()
    {
        _system.Firmware.BeforeSend = c => { if (c.Name.Contains("version")) throw new InvalidOperationException("unknown"); };
        var laptop = Create(settings: s => s with { Unlocked = true, Mode = PowerMode.Office });
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Gaming);
        await Tick(laptop, 2000);
        var sent = _system.Firmware.Sent.Count;
        await Tick(laptop, 2000);
        Assert.Equal(sent, _system.Firmware.Sent.Count);
        Assert.Equal([Office, Gaming], Writes());
    }

    [Theory]
    [InlineData(95, 0, 0, true)]
    [InlineData(95, 0, 2400, true)]
    [InlineData(95, 2400, 0, false)] // The graphics chip is cool, so its fan may rest.
    [InlineData(60, 0, 0, false)]
    public async Task Fans_that_stand_still_in_the_heat_are_reported_once(byte cpu, int fan1, int fan2, bool warns)
    {
        var laptop = Create();
        await laptop.StartAsync();
        _system.Firmware.AlterReply = r =>
        {
            r[4] = cpu;
            BitConverter.TryWriteBytes(r.AsSpan(12), fan1);
            BitConverter.TryWriteBytes(r.AsSpan(16), fan2);
            return r;
        };
        for (var i = 0; i < 4; i++) await laptop.ReadStatusAsync();
        Assert.Empty(_problems);
        for (var i = 0; i < 20; i++) await laptop.ReadStatusAsync();
        Assert.Equal(warns ? 1 : 0, _problems.Count);
        Assert.Empty(Writes());
    }

    [Fact]
    public async Task Brightness_keys_count_while_the_window_is_hidden()
    {
        // Nobody asks for readings here, just as when Hilt is in the tray.
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetLightingAsync(new() { Level = LightLevel.High });
        await Tick(laptop, 10);
        _system.Firmware.AlterReply = r => { r[20] = 1; return r; };
        await Tick(laptop, 10);
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal(LightLevel.Low, laptop.Settings.Lighting!.Level);
        Assert.EndsWith("3DB3FF11", Writes()[^1]); // Low, in the chosen color.
    }

    [Fact]
    public async Task Hidden_and_without_chosen_lights_the_firmware_is_left_alone()
    {
        var laptop = Create();
        await laptop.StartAsync();
        var sent = _system.Firmware.Sent.Count;
        await Tick(laptop, 100);
        Assert.Equal(sent, _system.Firmware.Sent.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_again_also_restores_the_choices(bool rule)
    {
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("not ready");
        var laptop = Create(settings: s => s with { Mode = PowerMode.Gaming, Automation = rule, PluggedIn = new() { Mode = PowerMode.Office } });
        await laptop.StartAsync();
        _system.Firmware.BeforeSend = null;
        await laptop.CheckAgainAsync();
        Assert.Equal([rule ? Office : Gaming], Writes());
    }

    [Fact]
    public async Task Choices_that_fail_at_the_start_are_tried_again()
    {
        FailWrites(6);
        var laptop = Create(settings: s => s with { Mode = PowerMode.Office, Lighting = new() });
        await laptop.StartAsync();
        await Tick(laptop, 20);
        Assert.Equal(PowerMode.Office, laptop.AppliedMode);
        Assert.Equal(2, Writes().Count);
        Assert.Empty(_problems);
    }

    [Fact]
    public async Task Choices_that_fail_after_sleep_are_tried_again()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        FailWrites(3);
        await Tick(laptop, 1, seconds: 3600);
        await Tick(laptop, 20);
        Assert.Equal([Office, Office], Writes());
    }

    [Fact]
    public async Task A_mode_that_times_out_after_sleep_is_tried_again()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        var slow = 1;
        _system.Firmware.BeforeSend = c => { if (c.IsWrite && slow-- > 0) throw new TimeoutException("Windows did not answer in time."); };
        await Tick(laptop, 1, seconds: 3600);
        await Tick(laptop, 10);
        Assert.Equal([Office, Office], Writes());
        Assert.Equal(PowerMode.Office, laptop.AppliedMode);
    }

    [Fact]
    public async Task Choosing_lights_does_not_cancel_a_mode_that_is_tried_again()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        using var hold = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        var failures = 3;
        _system.Firmware.BeforeSend = c =>
        {
            if (!c.IsWrite || failures-- <= 0) return;
            busy.Set();
            hold.Wait(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("busy");
        };
        var tick = Tick(laptop, 1, seconds: 3600);
        busy.Wait(TestContext.Current.CancellationToken);
        var lights = laptop.SetLightingAsync(new());
        hold.Set();
        await Task.WhenAll(tick, lights);
        await Tick(laptop, 10);
        Assert.Equal(2, Writes().Count(w => w == Office));
    }

    [Fact]
    public async Task A_rule_that_fails_is_tried_again()
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office } });
        await laptop.StartAsync();
        FailWrites(3);
        _system.OnBattery = true;
        await Tick(laptop, 20);
        Assert.Equal([Office], Writes());
    }

    [Fact]
    public async Task Firmware_that_keeps_refusing_is_reported_once_and_left_alone()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        FailWrites(int.MaxValue);
        await Tick(laptop, 1, seconds: 3600);
        await Tick(laptop, 100);
        Assert.Single(_problems);
        Assert.Null(laptop.AppliedMode); // Nobody knows now, so none is shown as active and each can be clicked.
    }

    /// <summary>Makes the next writes fail. Hilt itself tries each three times in a row.</summary>
    private void FailWrites(int count) =>
        _system.Firmware.BeforeSend = c => { if (c.IsWrite && count-- > 0) throw new InvalidOperationException("busy"); };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_chosen_right_after_waking_up_stays(bool unpluggedMeanwhile)
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true } }, wakeDelay: TimeSpan.FromMilliseconds(400));
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.HighPerformance);
        _system.OnBattery = unpluggedMeanwhile;
        var tick = Tick(laptop, 1, seconds: 3600);
        await laptop.SetModeAsync(PowerMode.Gaming);
        await laptop.SetLightingAsync(new() { Left = new(1, 2, 3) });
        await laptop.SetRefreshRateAsync(165);
        await tick;
        Assert.Equal((PowerMode.Gaming, 165, false), (laptop.AppliedMode, _system.GetDisplay().RefreshRate, laptop.LightsPaused));
        Assert.Equal(1, _system.Firmware.Mode);
        Assert.NotEqual(LightsOff, Writes()[^1]);
    }

    [Fact]
    public async Task What_is_chosen_right_after_unplugging_stays()
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office, RefreshRate = 60, LightsOff = true } });
        await laptop.StartAsync();
        await Tick(laptop, 2);
        _system.OnBattery = true;
        await laptop.SetModeAsync(PowerMode.Gaming); // Before Hilt has even noticed the charger.
        await Tick(laptop, 1);
        await laptop.SetLightingAsync(new() { Left = new(1, 2, 3) });
        await Tick(laptop, 3);
        Assert.Equal((PowerMode.Gaming, 60, false), (laptop.AppliedMode, _system.GetDisplay().RefreshRate, laptop.LightsPaused));

        // The next change of the charger counts again.
        _system.OnBattery = false;
        await Tick(laptop, 2);
        _system.OnBattery = true;
        await Tick(laptop, 2);
        Assert.Equal((PowerMode.Office, true), (laptop.AppliedMode, laptop.LightsPaused));
    }

    [Fact]
    public async Task A_mode_on_its_way_while_waking_up_stays()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        using var hold = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        _system.Firmware.BeforeSend = c => { if (c.IsWrite) { busy.Set(); hold.Wait(TimeSpan.FromSeconds(5)); } };
        var mode = Task.Run(() => laptop.SetModeAsync(PowerMode.Gaming), TestContext.Current.CancellationToken);
        busy.Wait(TestContext.Current.CancellationToken);
        var tick = Tick(laptop, 1, seconds: 3600);
        hold.Set();
        await Task.WhenAll(mode, tick);
        Assert.Equal((PowerMode.Gaming, (byte)1), (laptop.AppliedMode, _system.Firmware.Mode));
    }

    [Fact]
    public async Task Switching_automation_on_and_quickly_off_leaves_the_lights_on()
    {
        _system.OnBattery = true;
        var laptop = Create(settings: s => s with { Lighting = new() });
        await laptop.StartAsync();
        PowerRule plugged = new(), battery = new() { Mode = PowerMode.Office, LightsOff = true };
        using var hold = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        _system.BeforeWindowsPowerMode = () => { busy.Set(); hold.Wait(TimeSpan.FromSeconds(5)); };
        var on = Task.Run(() => laptop.SetAutomationAsync(true, plugged, battery), TestContext.Current.CancellationToken);
        busy.Wait(TestContext.Current.CancellationToken);
        var off = laptop.SetAutomationAsync(false, plugged, battery);
        hold.Set();
        await Task.WhenAll(on, off);
        Assert.False(laptop.LightsPaused);
        Assert.NotEqual(LightsOff, Writes()[^1]);
    }

    [Fact]
    public async Task Waking_up_leaves_the_power_mode_of_Windows_alone()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        _system.SetWindowsPowerMode(PowerMode.HighPerformance); // By hand, in Windows Settings.
        await Tick(laptop, 1, seconds: 3600);
        Assert.Equal(2, Writes().Count);
        Assert.Equal(PowerMode.HighPerformance, _system.WindowsPowerMode);
    }

    [Fact]
    public async Task A_refresh_rate_waits_for_the_screen_to_come_back()
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { RefreshRate = 60 } });
        await laptop.StartAsync();
        (_system.ScreenOff, _system.OnBattery) = (true, true);
        await Tick(laptop, 30);
        _system.ScreenOff = false;
        await Tick(laptop, 10);
        Assert.Equal(60, _system.GetDisplay().RefreshRate);
        Assert.Empty(_problems);
    }

    [Fact]
    public async Task A_charger_change_while_the_firmware_is_away_is_caught_up()
    {
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office } });
        await laptop.StartAsync();
        _system.Firmware.BeforeSend = _ => throw new InvalidOperationException("busy");
        await laptop.CheckAsync();
        _system.OnBattery = true;
        await Tick(laptop, 2);
        _system.Firmware.BeforeSend = null;
        await Tick(laptop, 20);
        Assert.Equal([Office], Writes());
    }

    [Fact]
    public async Task A_mode_that_timed_out_is_not_shown_as_the_old_one()
    {
        var laptop = Create();
        await laptop.StartAsync();
        await laptop.SetModeAsync(PowerMode.Office);
        _system.Firmware.BeforeSend = _ => throw new TimeoutException("Windows did not answer in time.");
        await laptop.SetModeAsync(PowerMode.Gaming);
        Assert.Null(laptop.AppliedMode); // It may still arrive.
        Assert.Equal(PowerMode.Office, laptop.Settings.Mode);
    }

    [Fact]
    public async Task Settings_that_could_not_be_read_are_reported()
    {
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "damaged");
        await Create().StartAsync();
        Assert.Contains("settings", Assert.Single(_problems));
    }

    /// <summary>Everything at once from many threads, on firmware that fails a third of the time.</summary>
    [Fact]
    public async Task The_last_choice_wins_after_chaos()
    {
        var shaky = new Random(3);
        _system.Firmware.BeforeSend = _ => { lock (shaky) if (shaky.Next(3) == 0) throw new InvalidOperationException("shaky"); };
        var laptop = Create(settings: s => s with { Automation = true, OnBattery = new() { Mode = PowerMode.Office, LightsOff = true, RefreshRate = 60 } });
        await laptop.StartAsync();
        var ticks = Task.Run(async () =>
        {
            for (var i = 0; i < 150; i++) { _system.OnBattery = i / 7 % 2 == 0; await Tick(laptop, 1, i % 40 == 0 ? 60 : 2); }
        }, TestContext.Current.CancellationToken);
        await Task.WhenAll([ticks, .. Enumerable.Range(0, 6).Select(n => Task.Run(async () =>
        {
            var random = new Random(n);
            for (var i = 0; i < 60; i++)
            {
                switch (random.Next(5))
                {
                    case 0: await laptop.SetModeAsync((PowerMode)random.Next(3)); break;
                    case 1: await laptop.SetLightingAsync(new() { Level = (LightLevel)random.Next(3), OneColor = false, Right = new((byte)i, 0, 0) }); break;
                    case 2: await laptop.ReadStatusAsync(); break;
                    case 3: await laptop.SetRefreshRateAsync(random.Next(2) == 0 ? 60 : 165); break;
                    default: await laptop.CheckAsync(); break;
                }
            }
        }))]);

        _system.Firmware.BeforeSend = null;
        await laptop.CheckAsync();
        await laptop.SetLightingAsync(new() { Left = new(9, 8, 7) });
        await laptop.SetModeAsync(PowerMode.Gaming);
        Assert.Equal((PowerMode.Gaming, (byte)1), (laptop.AppliedMode, _system.Firmware.Mode));
        Assert.Equal(["00FB00010600000007080912", Gaming], Writes()[^2..]);
        Assert.Equal((PowerMode.Gaming, new Rgb(9, 8, 7)), (laptop.Settings.Mode, laptop.Settings.Lighting!.Left));
        var reread = new SettingsStore(Path.Combine(_folder, "settings.json")).Current;
        Assert.Equal(laptop.Settings, reread);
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

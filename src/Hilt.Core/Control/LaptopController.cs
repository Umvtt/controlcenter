using Hilt.Core.Firmware;
using Hilt.Core.Machine;
using Hilt.Core.Host;

namespace Hilt.Core.Control;

/// <summary>
/// Owns the laptop's state: checks what is allowed, applies choices, remembers them, and reacts to the charger and
/// to waking up. The interface only talks to this class.
/// </summary>
public sealed class LaptopController : IDisposable
{
    private readonly ISystem _system;
    private readonly SettingsStore _store;
    private readonly Action<string> _log;
    private readonly FirmwareChannel _firmware;
    private readonly PowerWatcher _watcher = new();
    private readonly SemaphoreSlim _applying = new(1, 1);
    private readonly TimeSpan _wakeDelay;
    private readonly bool _isExcalibur;
    private DateTimeOffset _nextRetry;
    private TimeSpan _retryDelay = TimeSpan.FromSeconds(5);
    private int _versionRetries;
    private string? _lastReadError;
    private int _hotWithoutFans;
    private int _lightWrites;
    private bool _levelIsReported;
    private LightingSettings? _changedByKeys;

    public MachineIdentity Machine { get; }
    public Support Support { get; private set; } = Support.Unknown;
    public InterfaceInfo? Interface { get; private set; }

    /// <summary>The mode this app applied last. The firmware offers no safe way to ask for the current one.</summary>
    public PowerMode? AppliedMode { get; private set; }

    /// <summary>True while the lights are off because of the "on battery" rule.</summary>
    public bool LightsPaused { get; private set; }

    public AppSettings Settings => _store.Current;

    /// <summary>Raised after anything above changed, from any thread.</summary>
    public event Action? Changed;

    /// <summary>A problem the owner should see, from any thread.</summary>
    public event Action<string>? Problem;

    public LaptopController(ISystem system, SettingsStore store, Action<string> log, FirmwareTiming? timing = null, TimeSpan? wakeDelay = null)
    {
        _system = system;
        _store = store;
        _log = log;
        _wakeDelay = wakeDelay ?? TimeSpan.FromSeconds(4);
        Machine = system.GetIdentity();
        _isExcalibur = Machine.Manufacturer.Contains("CASPER", StringComparison.OrdinalIgnoreCase) ||
                       Machine.Model.Contains("EXCALIBUR", StringComparison.OrdinalIgnoreCase);
        _firmware = new FirmwareChannel(system.OpenFirmware(), timing);
        _log($"Machine: {Machine}");
    }

    public bool CanSetPower => IsAllowed(Support.Power);
    public bool CanSetLighting => IsAllowed(Support.Lighting);
    public bool NeedsUnlock => !Settings.Unlocked && (Support.Power == Access.NeedsConsent || Support.Lighting == Access.NeedsConsent);

    private bool IsAllowed(Access access) => access == Access.Allowed || (access == Access.NeedsConsent && Settings.Unlocked);

    /// <summary>Runs the read-only checks, then puts back what was chosen last time.</summary>
    public async Task StartAsync()
    {
        await CheckAsync().ConfigureAwait(false);
        _watcher.Tick(_system.IsOnBattery(), DateTimeOffset.UtcNow, _system.TimeAsleep());
        _nextRetry = DateTimeOffset.UtcNow + _retryDelay;
        await RestoreAsync(includeSaved: Settings.ReapplyOnStart, CurrentRule()?.Mode ?? Settings.Mode).ConfigureAwait(false);
    }

    public async Task CheckAsync()
    {
        StatusReading? status = null;
        InterfaceInfo? version = null;
        string? statusError = null, versionError = null;

        // Never talk to the firmware of a computer that is not an Excalibur, not even to read.
        if (_isExcalibur)
        {
            try { status = await _firmware.ReadStatusAsync().ConfigureAwait(false); }
            catch (FirmwareException e) { statusError = e.Message; }
            if (status is not null)
            {
                try { version = await _firmware.ReadInterfaceAsync().ConfigureAwait(false); }
                catch (FirmwareException e) { versionError = e.Message; }
            }
        }
        else
        {
            statusError = "Not checked, because this is not an Excalibur.";
        }

        Interface = version;
        Support = Support.Evaluate(Machine, status, statusError, version, versionError, _system.IsVendorAppRunning());
        foreach (var check in Support.Checks) _log($"Check: {check.Title}: {check.Outcome}. {check.Detail}");
        Changed?.Invoke();
    }

    public async Task<StatusReading?> ReadStatusAsync()
    {
        if (!Support.Monitoring) return null;
        try
        {
            var writes = Volatile.Read(ref _lightWrites);
            var status = await _firmware.ReadStatusAsync().ConfigureAwait(false);
            if (writes == Volatile.Read(ref _lightWrites)) FollowKeyboardKeys(status);
            WatchFans(status);
            _lastReadError = null;
            return status;
        }
        catch (FirmwareException e)
        {
            // Read again every two seconds: one line says it all.
            if (_lastReadError != e.Message) _log(e.Message);
            _lastReadError = e.Message;
            return null;
        }
    }

    /// <summary>
    /// Reading the status also raises the firmware's "software may set the fans" flag, exactly as Casper's app does.
    /// That is harmless until another fan tool has left a fixed speed behind, which would then stay in force. Hilt
    /// cannot set fans, but it can notice.
    /// </summary>
    private void WatchFans(StatusReading status)
    {
        const int tooHot = 85, readings = 5;
        _hotWithoutFans = status is { CpuTemperature: >= tooHot, CpuFanRpm: 0, GpuFanRpm: 0 } ? _hotWithoutFans + 1 : 0;
        if (_hotWithoutFans == readings)
            Report($"The processor is at {status.CpuTemperature} °C and both fans report 0 rpm. If the laptop feels hot and silent, shut it down completely. A fixed speed from another fan tool can cause this.");
    }

    /// <summary>
    /// The laptop's own Fn keys change the brightness behind the app's back. Follow them, but only once the firmware
    /// has proven that it reports the brightness, by repeating a level the app set itself. The change is only noted
    /// here: the laptop may also reset its lights while asleep, and only the next tick knows whether it slept.
    /// </summary>
    private void FollowKeyboardKeys(StatusReading status)
    {
        if (LightsPaused || status.KeyboardLevel is not { } reported || Settings.Lighting is not { } lighting) return;
        if (reported == lighting.Level)
        {
            if (reported != LightLevel.Off && Volatile.Read(ref _lightWrites) > 0) _levelIsReported = true;
        }
        else if (_levelIsReported)
        {
            Volatile.Write(ref _changedByKeys, lighting with { Level = reported });
        }
    }

    public async Task SetModeAsync(PowerMode mode)
    {
        if (await RunAsync(() => ApplyModeAsync(mode)).ConfigureAwait(false)) Save(s => s with { Mode = mode });
        Changed?.Invoke();
    }

    public async Task SetLightingAsync(LightingSettings lighting)
    {
        // Saved first: while a color is being dragged, the newest choice is what must survive.
        Volatile.Write(ref _changedByKeys, null);
        Save(s => s with { Lighting = lighting });
        LightsPaused = false;
        await RunAsync(() => ApplyLightingAsync(lighting)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task SetRefreshRateAsync(int hertz)
    {
        await RunAsync(() => ApplyRefreshRateAsync(hertz)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>Saves automation rules and applies the one for the current power source right away.</summary>
    public async Task SetAutomationAsync(bool enabled, PowerRule pluggedIn, PowerRule onBattery)
    {
        Save(s => s with { Automation = enabled, PluggedIn = pluggedIn, OnBattery = onBattery });
        await ApplyRuleAsync().ConfigureAwait(false);
        Changed?.Invoke();
    }

    public void Save(Func<AppSettings, AppSettings> change)
    {
        try { _store.Update(change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report($"Your settings could not be saved: {e.Message}");
        }
        Changed?.Invoke();
    }

    /// <summary>Call every <see cref="PowerWatcher.Interval"/>.</summary>
    public async Task TickAsync(DateTimeOffset now)
    {
        var wasOnBattery = _watcher.OnBattery;
        var change = _watcher.Tick(_system.IsOnBattery(), now, _system.TimeAsleep());
        if (NeedsRetry && now >= _nextRetry) await RetryAsync(now).ConfigureAwait(false);
        var changedByKeys = Interlocked.Exchange(ref _changedByKeys, null);
        if (changedByKeys is not null && change != PowerEvent.Resumed && !LightsPaused &&
            Settings.Lighting is { } current && current == changedByKeys with { Level = current.Level })
        {
            _log($"Keyboard brightness changed with the keyboard: {changedByKeys.Level}");
            Save(s => s with { Lighting = changedByKeys });
        }
        if (change == PowerEvent.None) return;
        _log($"Power: {change}");
        if (change == PowerEvent.Resumed)
        {
            // The embedded controller resets some of its state during sleep and needs a moment to wake up.
            await Task.Delay(_wakeDelay).ConfigureAwait(false);
            // Keep the mode in use before sleep, unless the charger changed meanwhile and a rule says otherwise.
            var ruleMode = _watcher.OnBattery != wasOnBattery ? CurrentRule()?.Mode : null;
            await RestoreAsync(includeSaved: true, ruleMode ?? AppliedMode).ConfigureAwait(false);
            Volatile.Write(ref _changedByKeys, null);
        }
        else
        {
            await ApplyRuleAsync().ConfigureAwait(false);
        }
        Changed?.Invoke();
    }

    /// <summary>Some firmware may never report its version, so that question is given up after a few tries.</summary>
    private bool NeedsRetry => _isExcalibur && (!Support.Monitoring || (Interface is null && _versionRetries < 5));

    /// <summary>Right after signing in, Windows may not have its firmware interface ready yet. Try again, less and less often.</summary>
    private async Task RetryAsync(DateTimeOffset now)
    {
        var (couldRead, couldSetPower) = (Support.Monitoring, CanSetPower);
        if (couldRead) _versionRetries++;
        _retryDelay = TimeSpan.FromSeconds(Math.Min(300, _retryDelay.TotalSeconds * 2));
        _nextRetry = now + _retryDelay;
        await CheckAsync().ConfigureAwait(false);
        if ((Support.Monitoring && !couldRead) || (CanSetPower && !couldSetPower))
            await RestoreAsync(includeSaved: Settings.ReapplyOnStart, CurrentRule()?.Mode ?? Settings.Mode).ConfigureAwait(false);
    }

    private async Task RestoreAsync(bool includeSaved, PowerMode? mode)
    {
        var rule = CurrentRule();
        if (includeSaved)
        {
            if (mode is { } m && CanSetPower) await RunAsync(() => ApplyModeAsync(m)).ConfigureAwait(false);
            if (Settings.Lighting is { } lighting && CanSetLighting && rule is not { LightsOff: true })
                await RunAsync(() => ApplyLightingAsync(lighting)).ConfigureAwait(false);
        }
        await ApplyRuleAsync(skipMode: includeSaved).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private PowerRule? CurrentRule() =>
        !Settings.Automation ? null : _watcher.OnBattery == true ? Settings.OnBattery : Settings.PluggedIn;

    private async Task ApplyRuleAsync(bool skipMode = false)
    {
        var rule = CurrentRule();
        if (!skipMode && rule?.Mode is { } mode && CanSetPower)
            await RunAsync(() => ApplyModeAsync(mode)).ConfigureAwait(false);
        if (rule?.RefreshRate is { } hertz)
            await RunAsync(() => ApplyRefreshRateAsync(hertz)).ConfigureAwait(false);

        if (!CanSetLighting) return;
        if (rule is { LightsOff: true })
        {
            LightsPaused = true;
            if (!await RunAsync(() => ApplyLightingAsync(new LightingSettings { Level = LightLevel.Off })).ConfigureAwait(false))
                LightsPaused = false;
        }
        else if (LightsPaused)
        {
            LightsPaused = false;
            var lighting = Settings.Lighting ?? new LightingSettings();
            await RunAsync(() => ApplyLightingAsync(lighting)).ConfigureAwait(false);
        }
    }

    private async Task ApplyModeAsync(PowerMode mode)
    {
        if (!CanSetPower) throw new InvalidOperationException("Power modes are locked on this machine. See System check.");
        await _firmware.SendAsync(FirmwareCommand.SetPowerMode(mode)).ConfigureAwait(false);
        AppliedMode = mode;
        _log($"Power mode: {mode}");
        if (!Settings.MatchWindowsPowerMode) return;
        try { _system.SetWindowsPowerMode(mode); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Not fatal: the laptop's own mode is already set.
            _log($"Windows power mode was not changed: {e.Message}");
        }
    }

    private async Task ApplyLightingAsync(LightingSettings lighting)
    {
        if (!CanSetLighting) throw new InvalidOperationException("Keyboard lighting is locked on this machine. See System check.");
        Interlocked.Increment(ref _lightWrites);
        Volatile.Write(ref _changedByKeys, null);
        await _firmware.SendAsync(lighting.ToCommands()).ConfigureAwait(false);
        Interlocked.Increment(ref _lightWrites);
    }

    private Task ApplyRefreshRateAsync(int hertz) => Task.Run(() =>
    {
        var display = _system.GetDisplay();
        // Closed lid or a rate this screen does not have: skip it instead of failing.
        if (display is null || !display.Available.Contains(hertz) || display.RefreshRate == hertz) return;
        _system.SetRefreshRate(hertz);
        _log($"Refresh rate: {hertz} Hz");
    });

    private async Task<bool> RunAsync(Func<Task> work)
    {
        await _applying.WaitAsync().ConfigureAwait(false);
        try
        {
            await work().ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Report(e.Message);
            return false;
        }
        finally { _applying.Release(); }
    }

    private void Report(string message)
    {
        _log($"Problem: {message}");
        Problem?.Invoke(message);
    }

    public void Dispose() => _firmware.Dispose();
}

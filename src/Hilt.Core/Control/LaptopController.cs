using Hilt.Core.Firmware;
using Hilt.Core.Machine;
using Hilt.Core.Host;

namespace Hilt.Core.Control;

/// <summary>
/// Owns the laptop's state: checks what is allowed, applies choices, remembers them, and reacts to the charger and
/// to waking up. The interface only talks to this class.
/// What a start, a rule or waking up calls for is first noted as owed and then sent. That way it waits while the
/// firmware or the screen is away, is tried again when it fails, and is dropped as soon as the owner chooses something.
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
    private DateTimeOffset _lastStatus;
    private int _hotWithoutFans;
    private int _lightWrites;
    private int _lightsWaiting;
    private bool _levelIsReported;
    private LightingSettings? _changedByKeys;

    [Flags] private enum Part { None = 0, Mode = 1, Lights = 2, Rate = 4 }

    /// <param name="Mode">Null for whichever mode is in force when its turn comes.</param>
    /// <param name="AlsoWindows">Waking up does not change the power mode of Windows, so there is nothing to set again there.</param>
    private sealed record OwedMode(PowerMode? Mode, bool AlsoWindows = true);

    private const int MaxTries = 4;
    private static readonly TimeSpan RetryOwed = TimeSpan.FromSeconds(6), KeyCheck = TimeSpan.FromSeconds(10);
    private readonly Lock _state = new(); // For everything below.
    private readonly Dictionary<Part, int> _tries = [];
    private OwedMode? _owedMode;
    private int? _owedRate;
    private bool _owedLights, _lightsOff;
    private Part _chosenEarly; // Chosen by hand after the charger changed, but before its rule was applied.
    private Part _chosenMeanwhile; // Chosen by hand while something owed for the same part was being sent.
    private DateTimeOffset _nextTry;

    public MachineIdentity Machine { get; }
    public Support Support { get; private set; } = Support.Unknown;
    public InterfaceInfo? Interface { get; private set; }

    /// <summary>The mode this app applied last. The firmware offers no safe way to ask for the current one.</summary>
    public PowerMode? AppliedMode { get; private set; }

    /// <summary>True while the lights are off because of the "on battery" rule.</summary>
    public bool LightsPaused => _lightsOff && CanSetLighting;

    /// <summary>Whether the lights were set since the start, so that the laptop shows what the settings say.</summary>
    public bool LightsAreSet => Volatile.Read(ref _lightWrites) > 0;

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
        _isExcalibur = Support.IsExcalibur(Machine);
        _firmware = new FirmwareChannel(system.OpenFirmware(), timing);
        _log($"Machine: {Machine}");
    }

    public bool CanSetPower => IsAllowed(Support.Power);
    public bool CanSetLighting => IsAllowed(Support.Lighting);
    public bool NeedsUnlock => !Settings.Unlocked && (Support.Power == Access.NeedsConsent || Support.Lighting == Access.NeedsConsent);

    /// <summary>Any other computer is never contacted.</summary>
    public bool IsExcalibur => _isExcalibur;

    private bool IsAllowed(Access access) => access == Access.Allowed || (access == Access.NeedsConsent && Settings.Unlocked);

    /// <summary>Runs the read-only checks, then puts back what was chosen last time.</summary>
    public async Task StartAsync()
    {
        if (_store.LoadProblem is { } problem) Report(problem);
        await CheckAsync().ConfigureAwait(false);
        _watcher.Tick(_system.IsOnBattery(), PowerWatcher.Now, _system.TimeAsleep());
        _nextRetry = PowerWatcher.Now + _retryDelay;
        lock (_state)
        {
            if (Settings.ReapplyOnStart)
            {
                if (Settings.Mode is { } mode) _owedMode = new(mode);
                _owedLights = Settings.Lighting is not null;
            }
            // Something may have been chosen by hand during the check.
            Owe(CurrentRule(), except: _chosenEarly);
            if (_chosenEarly.HasFlag(Part.Mode)) _owedMode = null;
            if (_chosenEarly.HasFlag(Part.Lights)) _owedLights = false;
            _chosenEarly = Part.None;
        }
        await PayAsync(PowerWatcher.Now).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>For the owner: checks again, and then catches up on everything that could not be set until now.</summary>
    public async Task CheckAgainAsync()
    {
        await CheckAsync().ConfigureAwait(false);
        await PayAsync(PowerWatcher.Now).ConfigureAwait(false);
        Changed?.Invoke();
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
            _lastStatus = PowerWatcher.Now;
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
        // Each chip with its own fan: the other one may rest while its chip is cool.
        const int tooHot = 85, readings = 5;
        var processor = status is { CpuTemperature: >= tooHot, CpuFanRpm: 0 };
        _hotWithoutFans = processor || status is { GpuTemperature: >= tooHot, GpuFanRpm: 0 } ? _hotWithoutFans + 1 : 0;
        if (_hotWithoutFans != readings) return;
        var (chip, heat) = processor ? ("processor", status.CpuTemperature) : ("graphics chip", status.GpuTemperature);
        Report($"The {chip} is at {heat} °C and its fan reports 0 rpm. If the laptop feels hot and silent, shut it down completely. A fixed speed from another fan tool can cause this.");
    }

    /// <summary>
    /// The laptop's own Fn keys change the brightness behind the app's back. Follow them, but only once the firmware
    /// has proven that it reports the brightness, by repeating a level the app set itself. The change is only noted
    /// here: the laptop may also reset its lights while asleep, and only the next tick knows whether it slept.
    /// </summary>
    private void FollowKeyboardKeys(StatusReading status)
    {
        if (_lightsOff || _owedLights || Volatile.Read(ref _lightsWaiting) > 0 || status.KeyboardLevel is not { } reported || Settings.Lighting is not { } lighting) return;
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
        Choose(Part.Mode);
        if (await RunAsync(() => ApplyModeAsync(mode, Settings.MatchWindowsPowerMode)).ConfigureAwait(false)) Save(s => s with { Mode = mode });
        Changed?.Invoke();
    }

    public async Task SetLightingAsync(LightingSettings lighting)
    {
        // Until the lights are set, the firmware still reports the old brightness. That is not a key press.
        Interlocked.Increment(ref _lightsWaiting);
        try
        {
            // Saved first: while a color is being dragged, the newest choice is what must survive.
            Volatile.Write(ref _changedByKeys, null);
            Save(s => s with { Lighting = lighting });
            Choose(Part.Lights);
            await RunAsync(() => ApplyLightingAsync(lighting)).ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref _lightsWaiting); }
        Changed?.Invoke();
    }

    public async Task SetRefreshRateAsync(int hertz)
    {
        Choose(Part.Rate);
        await RunAsync(() => ApplyRefreshRateAsync(hertz)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>A choice made by hand is newer than anything owed for the same part.</summary>
    private void Choose(Part part)
    {
        lock (_state)
        {
            _chosenMeanwhile |= part;
            if (part == Part.Mode) _owedMode = null;
            if (part == Part.Lights) _owedLights = _lightsOff = false;
            if (part == Part.Rate) _owedRate = null;
            if (_system.IsOnBattery() != _watcher.OnBattery) _chosenEarly |= part;
        }
    }

    /// <summary>Saves automation rules. What was just edited takes effect right away if it is for the current power source.</summary>
    public async Task SetAutomationAsync(bool enabled, PowerRule pluggedIn, PowerRule onBattery)
    {
        lock (_state)
        {
            var before = CurrentRule();
            Save(s => s with { Automation = enabled, PluggedIn = pluggedIn, OnBattery = onBattery });
            var rule = CurrentRule();
            if (before?.Mode is { } mode && mode != rule?.Mode && _owedMode?.Mode == mode) _owedMode = null;
            if (before?.RefreshRate is { } hertz && hertz != rule?.RefreshRate && _owedRate == hertz) _owedRate = null;
            Owe(rule, before);
        }
        await PayAsync(PowerWatcher.Now).ConfigureAwait(false);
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
        var onBattery = _system.IsOnBattery();
        var change = _watcher.Tick(onBattery, now, _system.TimeAsleep());
        if (change != PowerEvent.Resumed) await SaveKeyPressAsync(now, change).ConfigureAwait(false);

        if (change != PowerEvent.None)
        {
            _log($"Power: {change}");
            lock (_state)
            {
                if (change == PowerEvent.Resumed)
                {
                    // Set again what was in force before, also where that was changed by hand. The laptop may have
                    // forgotten it. The rules only count if the charger was plugged in or removed meanwhile.
                    _owedMode ??= new(null, AlsoWindows: false);
                    if (_lightWrites > 0) _owedLights = true;
                }
                if (_watcher.OnBattery != wasOnBattery) Owe(CurrentRule(), except: _chosenEarly);
                _chosenEarly = Part.None;
                _tries.Clear();
                _nextTry = now;
            }
        }
        else if (onBattery == _watcher.OnBattery)
        {
            lock (_state) _chosenEarly = Part.None; // It was only a loose plug.
        }

        // The embedded controller resets some of its state during sleep and needs a moment to wake up.
        if (change == PowerEvent.Resumed) await Task.Delay(_wakeDelay).ConfigureAwait(false);
        if (NeedsRetry && now >= _nextRetry) await RetryAsync(now).ConfigureAwait(false);
        if (now >= _nextTry) await PayAsync(now).ConfigureAwait(false);
        if (change == PowerEvent.Resumed)
        {
            // Readings from around the sleep may show lights the laptop had reset. Ask again soon, and believe it only
            // once it repeats what was just set.
            Volatile.Write(ref _changedByKeys, null);
            _levelIsReported = false;
            _lastStatus = default;
        }
        if (change != PowerEvent.None) Changed?.Invoke();
    }

    /// <summary>
    /// The brightness keys also work while the window is closed. Without asking now and then, the next restore would
    /// undo them. Only for lights that Hilt has set: until then there is nothing to restore.
    /// </summary>
    private async Task SaveKeyPressAsync(DateTimeOffset now, PowerEvent change)
    {
        if (LightsAreSet && !_lightsOff && CanSetLighting && (change != PowerEvent.None || now - _lastStatus >= KeyCheck))
        {
            await ReadStatusAsync().ConfigureAwait(false);
            _lastStatus = now;
        }
        var changedByKeys = Interlocked.Exchange(ref _changedByKeys, null);
        if (changedByKeys is null || _lightsOff || Settings.Lighting is not { } current || current != changedByKeys with { Level = current.Level }) return;
        _log($"Keyboard brightness changed with the keyboard: {changedByKeys.Level}");
        Save(s => s.Lighting == current ? s with { Lighting = changedByKeys } : s);
    }

    /// <summary>Some firmware may never report its version, so that question is given up after a few tries.</summary>
    private bool NeedsRetry => _isExcalibur && (!Support.Monitoring || (Interface is null && _versionRetries < 5));

    /// <summary>Right after signing in, Windows may not have its firmware interface ready yet. Try again, less and less often.</summary>
    private async Task RetryAsync(DateTimeOffset now)
    {
        if (Support.Monitoring) _versionRetries++;
        _retryDelay = TimeSpan.FromSeconds(Math.Min(300, _retryDelay.TotalSeconds * 2));
        _nextRetry = now + _retryDelay;
        await CheckAsync().ConfigureAwait(false);
        if (!NeedsRetry) _retryDelay = TimeSpan.FromSeconds(5);
    }

    private PowerRule? CurrentRule() =>
        !Settings.Automation ? null : _watcher.OnBattery == true ? Settings.OnBattery : Settings.PluggedIn;

    /// <summary>Notes what a rule calls for. Call under the lock.</summary>
    /// <param name="inForce">Parts of the rule that are the same here are left alone, so they do not undo a manual choice.</param>
    private void Owe(PowerRule? rule, PowerRule? inForce = null, Part except = Part.None)
    {
        if (rule?.Mode is { } mode && mode != inForce?.Mode && !except.HasFlag(Part.Mode)) _owedMode = new(mode);
        if (rule?.RefreshRate is { } hertz && hertz != inForce?.RefreshRate && !except.HasFlag(Part.Rate)) _owedRate = hertz;
        if (rule is { LightsOff: true })
        {
            if (inForce is not { LightsOff: true } && !except.HasFlag(Part.Lights)) _owedLights = _lightsOff = true;
        }
        else if (_lightsOff)
        {
            (_lightsOff, _owedLights) = (false, true);
        }
    }

    /// <summary>
    /// Sends what is owed, as far as that is possible now. Each part is taken off the list at the moment it is sent, so
    /// anything newer counts, and is put back if sending failed.
    /// </summary>
    private async Task PayAsync(DateTimeOffset now)
    {
        if (CanSetPower && _owedMode is not null)
        {
            OwedMode? owed = null;
            await PayAsync(Part.Mode, now, () =>
            {
                owed = Take(ref _owedMode);
                if (owed is { Mode: null }) owed = owed with { Mode = AppliedMode };
            }, async () =>
            {
                if (owed?.Mode is { } mode) await ApplyModeAsync(mode, owed.AlsoWindows && Settings.MatchWindowsPowerMode).ConfigureAwait(false);
                return true;
            }, () => _owedMode ??= owed, () => AppliedMode = null).ConfigureAwait(false);
        }
        if (_owedRate is not null)
        {
            int? owed = null;
            await PayAsync(Part.Rate, now, () => owed = Take(ref _owedRate),
                async () => owed is not { } hertz || await ApplyRefreshRateAsync(hertz).ConfigureAwait(false),
                () => _owedRate ??= owed, () => { }).ConfigureAwait(false);
        }
        if (CanSetLighting && _owedLights)
        {
            LightingSettings? owed = null;
            await PayAsync(Part.Lights, now, () =>
            {
                // Without a chosen color there is none to go back to: the laptop cannot say which one it had.
                if (Take(ref _owedLights)) owed = _lightsOff ? new() { Level = LightLevel.Off } : Settings.Lighting ?? new();
            }, async () =>
            {
                if (owed is not null) await ApplyLightingAsync(owed).ConfigureAwait(false);
                return true;
            }, () => _owedLights = true, () => { if (!_owedLights) _lightsOff = false; }).ConfigureAwait(false);
        }
    }

    /// <param name="send">False when this has to wait, which is not a failure.</param>
    private async Task PayAsync(Part part, DateTimeOffset now, Action take, Func<Task<bool>> send, Action putBack, Action giveUp)
    {
        await _applying.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_state)
            {
                _chosenMeanwhile &= ~part;
                take();
            }
            string? error = null;
            var done = false;
            try { done = await send().ConfigureAwait(false); }
            catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }

            lock (_state)
            {
                var tries = error is null ? 0 : _tries.GetValueOrDefault(part) + 1;
                var last = tries >= MaxTries;
                _tries[part] = last ? 0 : tries;
                if (done) return;
                if (last) giveUp();
                else
                {
                    _nextTry = now + RetryOwed;
                    // Whatever was chosen by hand meanwhile waits for its turn right behind this.
                    if (!_chosenMeanwhile.HasFlag(part)) putBack();
                }
                if (error is null) return;
                if (!last) { _log($"Will be tried again: {error}"); return; }
            }
            Report(error);
        }
        finally { _applying.Release(); }
    }

    private static T? Take<T>(ref T? owed)
    {
        var taken = owed;
        owed = default;
        return taken;
    }

    private async Task ApplyModeAsync(PowerMode mode, bool alsoWindows)
    {
        if (!CanSetPower) throw new InvalidOperationException("Power modes are locked on this machine. See System check.");
        try { await _firmware.SendAsync(FirmwareCommand.SetPowerMode(mode)).ConfigureAwait(false); }
        catch (FirmwareException e) when (e.MayStillArrive)
        {
            AppliedMode = null;
            throw;
        }
        AppliedMode = mode;
        _log($"Power mode: {mode}");
        if (!alsoWindows) return;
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

    /// <summary>False when the screen is off, as with a closed lid.</summary>
    private Task<bool> ApplyRefreshRateAsync(int hertz) => Task.Run(() =>
    {
        if (_system.GetDisplay() is not { } display) return false;
        // A rate this screen does not have: skip it instead of failing.
        if (!display.Available.Contains(hertz) || display.RefreshRate == hertz) return true;
        _system.SetRefreshRate(hertz);
        _log($"Refresh rate: {hertz} Hz");
        return true;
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

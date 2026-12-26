namespace Hilt.Core.Control;

public enum PowerEvent { None, PluggedIn, Unplugged, Resumed }

/// <summary>
/// Turns a steady tick into events. A change of power source has to hold for two ticks, so a loose plug does not
/// flip settings back and forth. A long gap between ticks means the laptop was asleep.
/// </summary>
public sealed class PowerWatcher
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(15);

    private bool? _settled;
    private bool? _candidate;
    private DateTimeOffset? _lastTick;

    public bool? OnBattery => _settled;

    public PowerEvent Tick(bool onBattery, DateTimeOffset now)
    {
        var slept = _lastTick is { } last && now - last > SleepGap;
        _lastTick = now;

        if (_settled is null)
        {
            _settled = onBattery;
            return PowerEvent.None;
        }
        if (slept)
        {
            _candidate = null;
            _settled = onBattery;
            return PowerEvent.Resumed;
        }
        if (onBattery == _settled)
        {
            _candidate = null;
            return PowerEvent.None;
        }
        if (_candidate != onBattery)
        {
            _candidate = onBattery;
            return PowerEvent.None;
        }
        _candidate = null;
        _settled = onBattery;
        return onBattery ? PowerEvent.Unplugged : PowerEvent.PluggedIn;
    }
}

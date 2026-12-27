namespace Hilt.Core.Control;

public enum PowerEvent { None, PluggedIn, Unplugged, Resumed }

/// <summary>
/// Turns a steady tick into events. A change of power source has to hold for two ticks, so a loose plug does not
/// flip settings back and forth. Sleep shows in the count of time asleep, however short it was, and otherwise as a
/// long gap between ticks.
/// </summary>
public sealed class PowerWatcher
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(15);

    private bool? _settled;
    private bool? _candidate;
    private DateTimeOffset? _lastTick;
    private TimeSpan? _lastAsleep;

    public bool? OnBattery => _settled;

    /// <summary>Time since Windows started. Unlike the clock on the wall, nobody can set it, so it never jumps.</summary>
    public static DateTimeOffset Now => DateTimeOffset.UnixEpoch + TimeSpan.FromMilliseconds(Environment.TickCount64);

    public PowerEvent Tick(bool onBattery, DateTimeOffset now, TimeSpan asleep = default)
    {
        var slept = (_lastTick is { } last && now - last > SleepGap) || (_lastAsleep is { } before && asleep - before > TimeSpan.FromSeconds(1));
        _lastTick = now;
        _lastAsleep = asleep;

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

using System.Globalization;
using Hilt.App.Controls;
using Hilt.Core.Control;
using Hilt.Core.Firmware;
using Hilt.Core.Host;

namespace Hilt.App.ViewModels;

public sealed class OverviewViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly Func<Func<Task>, Task> _run;
    private DisplayState? _display;

    public OverviewViewModel(LaptopController laptop, Func<Func<Task>, Task> run)
    {
        _laptop = laptop;
        _run = run;
        Modes = new(mode => _ = _run(() => _laptop.SetModeAsync(mode)), [.. ModeText.All.Select(m => (m, ModeText.Name(m), ModeText.Detail(m)))]);
        RefreshRates = new(_ => { });
    }

    public ChoiceGroup<PowerMode> Modes { get; }
    public ChoiceGroup<int> RefreshRates { get; private set; }
    public SensorHistory History { get; } = new();

    public bool CanSetPower => _laptop.CanSetPower;
    public bool ShowModeHint => _laptop.CanSetPower && _laptop.AppliedMode is null;

    public string CpuTemperature { get; private set; } = "–";
    public string CpuFan { get; private set; } = "";
    public string CpuLoad { get; private set; } = "";
    public string GpuTemperature { get; private set; } = "–";
    public string GpuFan { get; private set; } = "";
    public string GpuLoad { get; private set; } = "";
    public string BatteryPercent { get; private set; } = "–";
    public string BatteryDetail { get; private set; } = "";
    public string Memory { get; private set; } = "–";
    public string MemoryDetail { get; private set; } = "";
    public bool HasDisplay => _display is not null;
    public string DisplayDetail { get; private set; } = "The built-in screen is off.";

    public void ShowState()
    {
        Modes.Show(m => m == _laptop.AppliedMode);
        Raise(nameof(CanSetPower));
        Raise(nameof(ShowModeHint));
    }

    public void ShowDisplay(DisplayState? display)
    {
        var sameChoices = display is not null && _display is not null && display.Available.SequenceEqual(_display.Available);
        _display = display;
        if (!sameChoices && display is not null)
        {
            RefreshRates = new(hertz => _ = _run(() => _laptop.SetRefreshRateAsync(hertz)), [.. display.Available.Select(h => (h, $"{h} Hz", ""))]);
            Raise(nameof(RefreshRates));
        }
        RefreshRates.Show(h => h == display?.RefreshRate);
        DisplayDetail = display is null ? "The built-in screen is off."
            : display.Available.Count == 1 ? "This is the only rate at this resolution."
            : "A lower rate uses less battery.";
        Raise(nameof(HasDisplay));
        Raise(nameof(DisplayDetail));
    }

    public void ShowReadings(StatusReading? status, SystemReading system, GpuReading? gpu, BatteryReading? battery)
    {
        // Some of these laptops report a fixed 30 °C when the embedded controller cannot measure the graphics chip.
        var gpuTemperature = gpu?.Temperature ?? (status?.GpuTemperature == 30 ? null : status?.GpuTemperature);
        History.Add(status?.CpuTemperature, gpuTemperature);

        CpuTemperature = Degrees(status?.CpuTemperature);
        CpuFan = Fan(status?.CpuFanRpm);
        CpuLoad = $"{system.CpuLoad:0}% load";
        GpuTemperature = Degrees(gpuTemperature);
        GpuFan = Fan(status?.GpuFanRpm);
        GpuLoad = gpu is not null ? $"{gpu.Load}% load" + (gpu.Watts is { } w ? string.Create(CultureInfo.InvariantCulture, $", {w:0} W") : "")
            : system.OnBattery ? "Details paused on battery" : "";

        BatteryPercent = system.BatteryPercent is { } p ? $"{p}%" : "–";
        var flow = battery?.Watts switch
        {
            > 0.5 and var watts => string.Create(CultureInfo.InvariantCulture, $"Charging at {watts:0.0} W"),
            < -0.5 and var watts => string.Create(CultureInfo.InvariantCulture, $"Using {-watts:0.0} W"),
            _ => system.BatteryPercent is null ? "No battery found" : system.OnBattery ? "On battery" : "Plugged in",
        };
        BatteryDetail = battery?.HealthPercent is { } health ? $"{flow}. Holds {health:0}% of its original charge." : flow + ".";

        Memory = string.Create(CultureInfo.InvariantCulture, $"{system.MemoryUsedGb:0.0} GB");
        MemoryDetail = string.Create(CultureInfo.InvariantCulture, $"in use of {system.MemoryTotalGb:0} GB");
        RaiseAll();
    }

    private static string Degrees(int? value) => value is null ? "–" : $"{value}°";

    private static string Fan(int? rpm) => rpm switch
    {
        null => "Fan speed not reported",
        0 => "Fan stopped",
        _ => string.Create(CultureInfo.InvariantCulture, $"{rpm:N0} rpm"),
    };
}

/// <summary>The names Casper uses, so they match the manual and the stickers.</summary>
public static class ModeText
{
    public static readonly PowerMode[] All = [PowerMode.Office, PowerMode.Gaming, PowerMode.HighPerformance];

    public static string Name(PowerMode mode) => mode switch
    {
        PowerMode.Office => "Office",
        PowerMode.Gaming => "Gaming",
        _ => "High Performance",
    };

    public static string Detail(PowerMode mode) => mode switch
    {
        PowerMode.Office => "Quietest and coolest",
        PowerMode.Gaming => "Balanced for play",
        _ => "Full power, loudest fans",
    };
}

using Hilt.Core.Firmware;
using Hilt.Core.Machine;

namespace Hilt.Core.Host;

public sealed record SystemReading(double CpuLoad, double MemoryUsedGb, double MemoryTotalGb, bool OnBattery, int? BatteryPercent);

/// <param name="Watts">Positive while charging, negative while discharging.</param>
public sealed record BatteryReading(double? Watts, double? HealthPercent);

public sealed record GpuReading(string Name, int Temperature, int Load, double? Watts);

public sealed record DisplayState(int RefreshRate, IReadOnlyList<int> Available);

/// <summary>Everything the app needs from Windows that is not the laptop's own firmware.</summary>
public interface ISystem
{
    MachineIdentity GetIdentity();
    IFirmwareTransport OpenFirmware();
    bool IsVendorAppRunning();

    bool IsOnBattery();

    /// <summary>How long the computer has slept since it was started.</summary>
    TimeSpan TimeAsleep();
    SystemReading Read();
    BatteryReading? ReadBattery();
    GpuReading? ReadGpu();

    /// <summary>Lets the NVIDIA chip sleep again.</summary>
    void ReleaseGpu();

    /// <summary>Null when the built-in screen is off or cannot be identified.</summary>
    DisplayState? GetDisplay();
    void SetRefreshRate(int hertz);
    void SetWindowsPowerMode(PowerMode mode);

    void OpenFolder(string path);

    /// <summary>Null when starting with Windows is not possible from here, with the reason in <paramref name="reason"/>.</summary>
    bool? GetStartWithWindows(out string? reason);
    void SetStartWithWindows(bool enabled);
}

using EnumerationOptions = System.Management.EnumerationOptions;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Hilt.Core.Firmware;
using Hilt.Core.Host;
using Hilt.Core.Machine;
using Microsoft.Win32;

namespace Hilt.Windows;

public sealed class WindowsSystem : ISystem
{
    private static readonly string[] VendorProcesses = ["ControlCenter", "ControlCenterDaemon"];

    private readonly Nvml _nvml = new();
    private readonly Lock _cpuGate = new();
    private (ulong Idle, ulong Total) _lastCpu;

    public MachineIdentity GetIdentity()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return new MachineIdentity(
            Text(bios, "SystemManufacturer"), Text(bios, "SystemProductName"), Text(bios, "BaseBoardProduct"),
            Text(bios, "BIOSVersion"), Text(cpu, "ProcessorNameString"), Text(cpu, "Identifier"));

        static string Text(RegistryKey? key, string name) => (key?.GetValue(name) as string)?.Trim() ?? "";
    }

    public IFirmwareTransport OpenFirmware() => new WmiFirmwareTransport();

    public bool IsVendorAppRunning()
    {
        foreach (var name in VendorProcesses)
        {
            var found = Process.GetProcessesByName(name);
            foreach (var process in found) process.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }

    public bool IsOnBattery() => GetSystemPowerStatus(out var power) && power.AcLine == 0;

    public SystemReading Read()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref memory)) throw new Win32Exception();
        if (!GetSystemPowerStatus(out var power)) throw new Win32Exception();
        const double gigabyte = 1024 * 1024 * 1024;
        return new SystemReading(CpuLoad(), (memory.TotalPhysical - memory.AvailablePhysical) / gigabyte, memory.TotalPhysical / gigabyte,
            power.AcLine == 0, power.Percent <= 100 ? power.Percent : null);
    }

    private double CpuLoad()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) throw new Win32Exception();
        lock (_cpuGate)
        {
            // Kernel time already includes idle time.
            var total = kernel + user;
            var (lastIdle, lastTotal) = _lastCpu;
            _lastCpu = (idle, total);
            return lastTotal == 0 || total <= lastTotal ? 0 : Math.Clamp(100.0 * (1 - (double)(idle - lastIdle) / (total - lastTotal)), 0, 100);
        }
    }

    public BatteryReading? ReadBattery()
    {
        var status = First("SELECT ChargeRate, DischargeRate, Charging, Discharging FROM BatteryStatus");
        if (status is null) return null;
        double? watts = Equals(status["Charging"], true) ? Milliwatts(status["ChargeRate"])
            : Equals(status["Discharging"], true) ? -Milliwatts(status["DischargeRate"]) : 0;

        var full = Number(First("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")?["FullChargedCapacity"]);
        var design = Number(First("SELECT DesignedCapacity FROM BatteryStaticData")?["DesignedCapacity"]);
        double? health = full is > 0 && design is > 0 ? Math.Min(100, 100.0 * full.Value / design.Value) : null;
        return new BatteryReading(watts, health);

        static long? Number(object? value) => value is null ? null : Convert.ToInt64(value);
        // Some batteries report 0x80000000 for "unknown".
        static double? Milliwatts(object? value) => Number(value) is { } n and >= 0 and < 400_000 ? n / 1000.0 : null;

        static Dictionary<string, object?>? First(string query)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new ObjectQuery(query), new EnumerationOptions { Timeout = TimeSpan.FromSeconds(3) });
                using var results = searcher.Get();
                foreach (var result in results)
                {
                    using (result) return result.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value);
                }
            }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { }
            return null;
        }
    }

    public GpuReading? ReadGpu() => _nvml.Read();
    public void ReleaseGpu() => _nvml.Close();

    public DisplayState? GetDisplay()
    {
        try { return InternalDisplay.Get(); }
        catch (Win32Exception) { return null; }
    }

    public void SetRefreshRate(int hertz) => InternalDisplay.Set(hertz);

    /// <summary>The same switch as Settings > System > Power > Power mode.</summary>
    public void SetWindowsPowerMode(PowerMode mode)
    {
        var result = PowerSetActiveOverlayScheme(mode switch
        {
            PowerMode.HighPerformance => new Guid("ded574b5-45a0-4f42-8737-46345c09c238"),
            PowerMode.Office => new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"),
            _ => Guid.Empty,
        });
        if (result != 0) throw new Win32Exception((int)result);
    }

    public bool? GetStartWithWindows(out string? reason) => StartupTask.Get(out reason);
    public void SetStartWithWindows(bool enabled) => StartupTask.Set(enabled);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, BatteryFlag, Percent, SaverOn;
        public uint LifeTime, FullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid scheme);
}

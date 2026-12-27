using System.ComponentModel;
using System.Diagnostics;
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

    /// <summary>Whether this copy is in Program Files, where only administrators can replace it.</summary>
    public static bool IsInstalled => StartupTask.IsProtectedLocation(Environment.ProcessPath);

    /// <summary>
    /// Call first. From here on, libraries are only looked for beside the program and in System32, and never in the
    /// current folder or in the PATH, where any program can put a file.
    /// </summary>
    public static void RestrictLibraries() => SetDefaultDllDirectories(ApplicationFolder | System32Folder);

    /// <summary>Allows the copy that is already running to come to the front when the owner starts a second one.</summary>
    public static void AllowOtherToFront() => AllowSetForegroundWindow(AnyProcess);

    /// <summary>
    /// A closing program lets go of its mutex a moment before Windows lets go of its files. The installer needs the
    /// files, so wait for the end of the process itself. False when one is still there after the time limit.
    /// </summary>
    public static bool WaitForOtherCopies(TimeSpan limit)
    {
        var end = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)))
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || !IsSameProgram(process)) continue;
                    if (!process.WaitForExit((int)Math.Max(0, end - Environment.TickCount64))) return false;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // Gone already.
            }
        }
        return true;

        static bool IsSameProgram(Process process)
        {
            try { return string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase); }
            catch (Win32Exception) { return true; } // Too far into closing to say.
        }
    }

    /// <summary>
    /// Opens a folder without asking the registry which program does that: the answer for the current user can be
    /// changed by any program, and Hilt would start it as administrator.
    /// </summary>
    public void OpenFolder(string path)
    {
        var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        explorer.ArgumentList.Add(path);
        Process.Start(explorer)?.Dispose();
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

    public TimeSpan TimeAsleep()
    {
        // One clock counts everything since the start of Windows, the other leaves out sleep.
        if (!QueryUnbiasedInterruptTime(out var awake)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(Environment.TickCount64) - TimeSpan.FromTicks((long)awake);
    }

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
        try
        {
            using var connection = new WmiConnection(@"root\WMI");
            using var status = connection.First("SELECT * FROM BatteryStatus");
            if (status is null) return null;
            var watts = status.Flag("Charging") ? Watts(status.Number("ChargeRate"))
                : status.Flag("Discharging") ? -Watts(status.Number("DischargeRate")) : 0;

            using var full = connection.First("SELECT * FROM BatteryFullChargedCapacity");
            using var design = connection.First("SELECT * FROM BatteryStaticData");
            double? health = full?.Number("FullChargedCapacity") is > 0 and var now && design?.Number("DesignedCapacity") is > 0 and var original
                ? Math.Min(100, 100.0 * now / original) : null;
            return new BatteryReading(watts, health);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or TimeoutException) { return null; }

        // Some batteries report 0x80000000 for "unknown", which arrives as a negative number.
        static double? Watts(long? milliwatts) => milliwatts is >= 0 and < 400_000 ? milliwatts / 1000.0 : null;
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
    [DllImport("kernel32.dll")] private static extern bool QueryUnbiasedInterruptTime(out ulong time);
    private const uint ApplicationFolder = 0x200, System32Folder = 0x800;
    [DllImport("kernel32.dll")] private static extern bool SetDefaultDllDirectories(uint folders);
    private const int AnyProcess = -1;
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid scheme);
}

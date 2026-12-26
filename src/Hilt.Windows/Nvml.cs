using System.Runtime.InteropServices;
using System.Text;
using Hilt.Core.Host;

namespace Hilt.Windows;

/// <summary>
/// NVIDIA's own monitoring library, installed with the graphics driver. While it is open the graphics chip stays
/// awake, so <see cref="Close"/> is called whenever nobody is looking at the numbers.
/// </summary>
internal sealed class Nvml
{
    private readonly Lock _gate = new();
    private nint _device;
    private bool _open;
    private bool _missing;

    public GpuReading? Read()
    {
        lock (_gate)
        {
            if (_missing) return null;
            try
            {
                if (!_open)
                {
                    if (nvmlInit_v2() != 0) return null;
                    _open = true;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0) { CloseCore(); return null; }
                }
                if (nvmlDeviceGetTemperature(_device, 0, out var temperature) != 0 ||
                    nvmlDeviceGetUtilizationRates(_device, out var load) != 0)
                {
                    // Happens after a driver update or when the chip was switched off: start over next time.
                    CloseCore();
                    return null;
                }
                double? watts = nvmlDeviceGetPowerUsage(_device, out var milliwatts) == 0 ? milliwatts / 1000.0 : null;
                var name = new byte[96];
                var text = nvmlDeviceGetName(_device, name, (uint)name.Length) == 0
                    ? Encoding.UTF8.GetString(name).TrimEnd('\0') : "NVIDIA graphics";
                return new GpuReading(text, (int)temperature, (int)load.Gpu, watts);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                _missing = true;
                return null;
            }
        }
    }

    public void Close() { lock (_gate) CloseCore(); }

    private void CloseCore()
    {
        if (!_open) return;
        _open = false;
        _ = nvmlShutdown();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu, Memory; }

    private const string Library = "nvml.dll";
    [DllImport(Library)] private static extern int nvmlInit_v2();
    [DllImport(Library)] private static extern int nvmlShutdown();
    [DllImport(Library)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DllImport(Library)] private static extern int nvmlDeviceGetTemperature(nint device, int sensor, out uint temperature);
    [DllImport(Library)] private static extern int nvmlDeviceGetUtilizationRates(nint device, out Utilization utilization);
    [DllImport(Library)] private static extern int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
    [DllImport(Library)] private static extern int nvmlDeviceGetName(nint device, byte[] name, uint length);
}

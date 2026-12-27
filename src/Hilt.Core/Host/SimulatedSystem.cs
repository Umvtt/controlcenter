using System.Buffers.Binary;
using Hilt.Core.Firmware;
using Hilt.Core.Machine;

namespace Hilt.Core.Host;

/// <summary>A pretend G911 for "--demo" and for tests. It answers the same bytes a real one does.</summary>
public sealed class SimulatedSystem : ISystem
{
    private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
    private DisplayState _display = new(165, [60, 165]);
    private bool _startWithWindows;

    public MachineIdentity Identity { get; init; } = new("CASPER BILGISAYAR SISTEMLERI", "EXCALIBUR G911", "NLXB", "CP132",
        "11th Gen Intel Core i7-11800H", "Intel64 Family 6 Model 141 Stepping 1");
    public SimulatedFirmware Firmware { get; init; } = new();
    public bool OnBattery { get; set; }
    public bool VendorAppRunning { get; set; }
    public PowerMode? WindowsPowerMode { get; private set; }

    private double Seconds => (DateTimeOffset.UtcNow - _start).TotalSeconds;

    public MachineIdentity GetIdentity() => Identity;
    public IFirmwareTransport OpenFirmware() => Firmware;
    public bool IsVendorAppRunning() => VendorAppRunning;
    public bool IsOnBattery() => OnBattery;
    public TimeSpan Asleep { get; set; }
    public TimeSpan TimeAsleep() => Asleep;
    public bool GpuInUse { get; private set; }
    public Action? BeforeGpu { get; set; }
    public int DisplayReads { get; private set; }

    public SystemReading Read() => new(Math.Clamp(34 + 22 * Math.Sin(Seconds / 7) + 6 * Math.Sin(Seconds), 0, 100),
        13.4, 31.7, OnBattery, OnBattery ? 64 : 96);
    public BatteryReading ReadBattery() => new(OnBattery ? -21.4 : 0, 91);
    public GpuReading ReadGpu()
    {
        BeforeGpu?.Invoke();
        GpuInUse = true;
        return Gpu();
    }

    private GpuReading Gpu() => new("NVIDIA GeForce RTX 3070 Laptop GPU", (int)(58 + 5 * Math.Sin(Seconds / 9)), (int)(48 + 30 * Math.Sin(Seconds / 11)), 78.2);

    public void ReleaseGpu() => GpuInUse = false;
    public void OpenFolder(string path) { }

    public bool ScreenOff { get; set; }
    DisplayState? ISystem.GetDisplay() => ScreenOff ? null : GetDisplay();
    public DisplayState GetDisplay() { DisplayReads++; return _display; }
    public void SetRefreshRate(int hertz) => _display = _display with { RefreshRate = hertz };
    public Action? BeforeWindowsPowerMode { get; set; }
    public void SetWindowsPowerMode(PowerMode mode) { BeforeWindowsPowerMode?.Invoke(); WindowsPowerMode = mode; }
    public bool? GetStartWithWindows(out string? reason) { reason = null; return _startWithWindows; }
    public Action? BeforeStartWithWindows { get; set; }
    public void SetStartWithWindows(bool enabled) { BeforeStartWithWindows?.Invoke(); _startWithWindows = enabled; }
}

public sealed class SimulatedFirmware : IFirmwareTransport
{
    private readonly Lock _gate = new();
    private readonly List<string> _sent = [];
    private readonly long _start = Environment.TickCount64;
    private byte[] _buffer = new byte[FirmwareCommand.Length];
    private byte _level = 2;

    public ushort InterfaceVersion { get; init; } = 512;
    public byte Mode { get; private set; } = 1;

    /// <summary>Lets a test break or delay individual calls.</summary>
    public Action<FirmwareCommand>? BeforeSend { get; set; }
    public Func<byte[], byte[]>? AlterReply { get; set; }
    public int Resets { get; private set; }

    /// <summary>Every command received so far, as hex without trailing zeroes.</summary>
    public IReadOnlyList<string> Sent { get { lock (_gate) return [.. _sent]; } }

    public void Send(FirmwareCommand command)
    {
        BeforeSend?.Invoke(command);
        lock (_gate)
        {
            _buffer = command.ToArray();
            _sent.Add(Convert.ToHexString(_buffer.AsSpan(0, 12)));
            var function = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(2));
            if (function == 0x0300) Mode = _buffer[4];
            if (function == 0x0100) _level = (byte)(_buffer[11] & 0x0F);
        }
    }

    public byte[] Receive()
    {
        lock (_gate)
        {
            var reply = (byte[])_buffer.Clone();
            var function = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(2));
            var t = (Environment.TickCount64 - _start) / 1000.0;
            var heat = Mode switch { 0 => 1.0, 1 => 0.7, _ => 0.35 };
            void Put(int offset, double value) => BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), (uint)value);
            if (function == 0x0200)
            {
                Put(4, 48 + 26 * heat + 4 * Math.Sin(t / 5));
                Put(8, 44 + 20 * heat + 3 * Math.Sin(t / 8));
                Put(12, 1500 + 3000 * heat + 60 * Math.Sin(t / 3));
                Put(16, 1400 + 2900 * heat + 60 * Math.Sin(t / 4));
                Put(20, _level);
            }
            else if (function == 0x0201)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(reply, InterfaceVersion);
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(2), 0);
                Put(4, 0x37);
            }
            return AlterReply?.Invoke(reply) ?? reply;
        }
    }

    public void Reset() => Resets++;
    public void Dispose() { }
}

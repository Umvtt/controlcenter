using System.Buffers.Binary;

namespace Hilt.Core.Firmware;

/// <summary>Temperatures and fan speeds from the embedded controller. A null value means "not reported".</summary>
public sealed record StatusReading(int CpuTemperature, int? GpuTemperature, int? CpuFanRpm, int? GpuFanRpm, LightLevel? KeyboardLevel)
{
    private const int MaxRpm = 10_000;

    /// <summary>Rejects the whole reply unless the header matches and the CPU temperature is physically possible.</summary>
    public static bool TryParse(ReadOnlySpan<byte> reply, out StatusReading reading)
    {
        reading = null!;
        if (!FirmwareCommand.IsStatusReply(reply)) return false;

        var cpu = BinaryPrimitives.ReadUInt32LittleEndian(reply[4..]);
        var gpu = BinaryPrimitives.ReadUInt32LittleEndian(reply[8..]);
        var cpuFan = BinaryPrimitives.ReadUInt32LittleEndian(reply[12..]);
        var gpuFan = BinaryPrimitives.ReadUInt32LittleEndian(reply[16..]);
        var level = BinaryPrimitives.ReadUInt32LittleEndian(reply[20..]);
        if (cpu is < 5 or > 115) return false;

        reading = new StatusReading(
            (int)cpu,
            gpu is >= 5 and <= 115 ? (int)gpu : null,
            cpuFan <= MaxRpm ? (int)cpuFan : null,
            gpuFan <= MaxRpm ? (int)gpuFan : null,
            level <= 2 ? (LightLevel)level : null);
        return true;
    }
}

/// <param name="Version">Interface level; 262 and later use the three-mode power scheme.</param>
/// <param name="Sku">The manufacturer's internal model number.</param>
public sealed record InterfaceInfo(int Version, uint Sku)
{
    public const int ThreeModePower = 262;

    public static bool TryParse(ReadOnlySpan<byte> reply, out InterfaceInfo info)
    {
        info = null!;
        if (!FirmwareCommand.IsInterfaceReply(reply)) return false;
        info = new InterfaceInfo(BinaryPrimitives.ReadUInt16LittleEndian(reply), BinaryPrimitives.ReadUInt32LittleEndian(reply[4..]));
        return true;
    }
}

using System.Buffers.Binary;

namespace Hilt.Core.Firmware;

/// <summary>Performance modes of 11th-gen and newer Excalibur laptops. The numbers are what the firmware expects.</summary>
public enum PowerMode : byte
{
    HighPerformance = 0,
    Gaming = 1,
    Office = 2,
}

/// <summary>
/// Keyboard zones, named by where they physically are. The firmware counts from the right,
/// so the left (WASD) zone is number 5.
/// </summary>
public enum KeyboardZone : byte
{
    Right = 3,
    Middle = 4,
    Left = 5,
    All = 6,
}

/// <summary>Lighting effects the keyboard controller animates by itself.</summary>
public enum LightEffect : byte
{
    Static = 1,
    Breathing = 3,
    ColorCycle = 6,
    Rainbow = 7,
}

public enum LightLevel : byte
{
    Off = 0,
    Low = 1,
    High = 2,
}

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? text, out Rgb color)
    {
        color = default;
        var hex = text?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } ||
            !uint.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var value)) return false;
        color = new Rgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }
}

/// <summary>
/// One 32-byte request to the laptop's firmware.
///
/// This type is the safety boundary of the whole app. The constructor is private and the four factory
/// methods below are the only way to make a command, so nothing else can ever reach the hardware.
/// Deliberately absent, because they are harmful on some firmware of this family:
///   read  0x0300  looks like "get power mode" but overwrites the mode with 0
///   read  0x0202  writes to CMOS and the embedded controller even when read
///   write 0x0205 / 0x0206  manual fan duty; a value of 0 stops the fan and the firmware does not step in
///   write 0x0203  graphics switch; takes effect at the next boot and can leave the screen black
/// </summary>
public sealed class FirmwareCommand
{
    public const int Length = 32;

    private const ushort Read = 0xFA00;
    private const ushort Write = 0xFB00;
    private const ushort Lighting = 0x0100;
    private const ushort Status = 0x0200;
    private const ushort Interface = 0x0201;
    private const ushort Power = 0x0300;
    private const ushort UnknownCommand = 0x1000;

    private readonly byte[] _bytes = new byte[Length];

    public string Name { get; }

    /// <summary>True when the command changes something, false when it only asks for information.</summary>
    public bool IsWrite { get; }

    private FirmwareCommand(string name, ushort group, ushort function, uint first = 0, uint second = 0)
    {
        Name = name;
        IsWrite = group == Write;
        BinaryPrimitives.WriteUInt16LittleEndian(_bytes, group);
        BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(2), function);
        BinaryPrimitives.WriteUInt32LittleEndian(_bytes.AsSpan(4), first);
        BinaryPrimitives.WriteUInt32LittleEndian(_bytes.AsSpan(8), second);
    }

    public byte[] ToArray() => (byte[])_bytes.Clone();

    /// <summary>
    /// Also sets the firmware's "software may set the fans" flag (OMCC), as in Casper's own app. Without a fixed speed
    /// from another tool, the firmware keeps running the fans.
    /// </summary>
    public static FirmwareCommand ReadStatus() => new("read status", Read, Status);

    public static FirmwareCommand ReadInterface() => new("read interface version", Read, Interface);

    public static FirmwareCommand SetPowerMode(PowerMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return new($"set power mode {mode}", Write, Power, (uint)mode);
    }

    public static FirmwareCommand SetLight(KeyboardZone zone, LightEffect effect, LightLevel level, Rgb color)
    {
        if (!Enum.IsDefined(zone)) throw new ArgumentOutOfRangeException(nameof(zone));
        if (!Enum.IsDefined(effect)) throw new ArgumentOutOfRangeException(nameof(effect));
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));

        // [effect:4][level:4][red:8][green:8][blue:8]. "Off" is all zeroes.
        var packed = level == LightLevel.Off
            ? 0u
            : (uint)effect << 28 | (uint)level << 24 | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
        return new($"set light {zone} {effect} {level} {color}", Write, Lighting, (uint)zone, packed);
    }

    internal static bool IsStatusReply(ReadOnlySpan<byte> reply) =>
        reply.Length >= Length &&
        BinaryPrimitives.ReadUInt16LittleEndian(reply) == Read &&
        BinaryPrimitives.ReadUInt16LittleEndian(reply[2..]) == Status;

    /// <summary>
    /// The firmware replaces the first word with its version; an untouched request is not an answer. The G911's
    /// firmware also blanks the second word, others leave the question in it. 0x1000 means "unknown command".
    /// </summary>
    internal static bool IsInterfaceReply(ReadOnlySpan<byte> reply) =>
        reply.Length >= Length &&
        BinaryPrimitives.ReadUInt16LittleEndian(reply[2..]) is Interface or 0 &&
        BinaryPrimitives.ReadUInt16LittleEndian(reply) is not (Read or Write or UnknownCommand or 0);
}
